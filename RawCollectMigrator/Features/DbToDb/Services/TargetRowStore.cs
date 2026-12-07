using System.Data;
using System.Text;
using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Infrastructure;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 이관 중 타겟 테이블에 직접 묻고 쓰는 일을 맡는다(<see cref="DbToDbExecutor"/> 에서 분리).
/// 멱등 대조(복합 자연키 · 부모별 자식 수 · 링크 튜플), 기존 행 읽기, INSERT 실행, 전량 재구축 삭제.
/// 실행의 공유 타겟 연결 · 트랜잭션 안에서만 동작한다.
/// </summary>
internal sealed class TargetRowStore
{
    private readonly DbToDbOptions _opt;
    private readonly Action<string> _log;
    private readonly CryptoContext _crypto;
    private readonly IdRemapper _ids;
    private readonly SqlConnection? _tcn;
    private readonly SqlTransaction? _tx;
    private readonly Dictionary<string, HashSet<long>>? _classScope;

    /// <param name="opt">이관 옵션.</param>
    /// <param name="log">진행 로그 싱크.</param>
    /// <param name="crypto">복호화 상태(자연키 대조 값 해석).</param>
    /// <param name="ids">소스 PK → 타겟 RECORD_ID 매핑(FK 치환).</param>
    /// <param name="tcn">공유 타겟 연결.</param>
    /// <param name="tx">Trial · Commit 트랜잭션. DryRun 이면 null.</param>
    /// <param name="classScope">CLASS 범위 필터(테이블 → 허용 소스 PK). null 이면 전체.</param>
    internal TargetRowStore(DbToDbOptions opt, Action<string> log, CryptoContext crypto, IdRemapper ids,
                            SqlConnection? tcn, SqlTransaction? tx, Dictionary<string, HashSet<long>>? classScope)
    {
        _opt = opt;
        _log = log;
        _crypto = crypto;
        _ids = ids;
        _tcn = tcn;
        _tx = tx;
        _classScope = classScope;
    }

    /// <summary>현재 이관 중인 테이블의 결과 객체(경고 카운터 누적용). 테이블마다 갱신된다.</summary>
    internal TableResult? CurrentResult { get; set; }
    /// <summary>dedup 키 값이 비어 대조가 불가능했음을 테이블·컬럼당 1회만 알린다.</summary>
    private readonly HashSet<string> _dedupWarned = new(StringComparer.OrdinalIgnoreCase);

    private void WarnDedupUnusable(TablePlan plan, string keyCol, bool mapped)
    {
        if (CurrentResult != null) CurrentResult.DedupUnusableWarnings++;
        if (!_dedupWarned.Add($"{plan.SourceTable}.{keyCol}")) return;
        _log($"    ! {plan.SourceTable}: dedup 키 '{keyCol}' 값이 비어 있어 중복 대조를 건너뜁니다 " +
             (mapped ? "(소스 값이 NULL 또는 복호화 실패)." : "(소스에 대응 컬럼 없음).") +
             " 해당 행은 INSERT 됩니다 — 재실행 시 중복이 생길 수 있습니다.");
    }

    /// <summary>
    /// 복합 자연키(부모 FK + DedupKeyColumns)로 타겟에 이미 있는 행의 RECORD_ID 를 찾는다.
    /// 공유 타겟 연결·트랜잭션으로 조회하므로, 같은 실행에서 앞서 넣은 행도 대조된다.
    ///
    /// 부모 FK 는 SubtreeParentColumn(CLASS 계보)을 우선 쓰되, 지정이 없으면 첫 번째 필수 FK를
    /// 쓴다 — PULSES→ACTIVE_SONAR 처럼 CLASS 계보가 아닌 부모를 가진 테이블도 복합키 멱등을
    /// 쓸 수 있게 하기 위함이다. FK 가 아예 없는 테이블(WEAPON 등)은 키 컬럼만으로 대조한다.
    /// </summary>
    internal async Task<long?> FindExistingByCompositeKeyAsync(
        TablePlan plan, IReadOnlyList<string> dedupKeys, IReadOnlyDictionary<string, string> tgtToSrc,
        IReadOnlyDictionary<string, object?> row, long srcPk,
        IReadOnlyList<TargetColumn> insertable, InsertValueBuilder values, CancellationToken ct)
    {
        var pfk = DedupParentLink(plan);

        object? parentValue = null;
        if (pfk != null)
        {
            var tc = insertable.FirstOrDefault(c =>
                c.Name.Equals(pfk.TargetColumn, StringComparison.OrdinalIgnoreCase));
            if (!values.TryResolveCompositeParent(plan, tc, pfk, row, srcPk, out parentValue)) return null;
        }

        var where = new List<string>();
        var pars = new List<(string Name, object Value)>();
        if (pfk != null) AddEq(where, pars, pfk.TargetColumn, parentValue);
        if (!TryAddKeyConditions(plan, dedupKeys, tgtToSrc, row, srcPk, insertable, where, pars)) return null;

        await using var cmd = _tcn!.CreateCommand();
        if (_tx != null) cmd.Transaction = _tx;
        // ORDER BY — 같은 키의 행이 여러 벌이면(기준본의 중복 적재) 어느 것을 재사용할지가 실행마다 같아야 한다.
        cmd.CommandText = $"SELECT TOP 1 RECORD_ID FROM [{plan.TargetTable}] WHERE {string.Join(" AND ", where)} ORDER BY RECORD_ID";
        foreach (var (nm, v) in pars)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = nm; p.Value = v;
            // [찾기:시각정밀도] 복합키에 시각 열이 끼면 대조도 datetime2 로 해야 한다 —
            //   추론 타입(SqlDbType.DateTime)은 1/300초로 깎여 7자리 저장값과 안 맞는다(SqlTime).
            SqlTime.CoerceDateTime2(p);
            cmd.Parameters.Add(p);
        }
        var r = await cmd.ExecuteScalarAsync(ct);
        return r == null || r == DBNull.Value ? null : Convert.ToInt64(r);
    }

    internal async Task<List<ReusedRowMatcher.Row>> ReadFrameIdentityRowsAsync(
        string table, IReadOnlyList<TargetColumn> columns, CancellationToken ct)
    {
        var rows = new List<ReusedRowMatcher.Row>();
        await using var command = _tcn!.CreateCommand();
        if (_tx != null) command.Transaction = _tx;
        command.CommandTimeout = 300;
        command.CommandText = $"SELECT [RECORD_ID], {string.Join(", ", columns.Select(c => "[" + c.Name + "]"))} FROM [{table}]";
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            rows.Add(new(Convert.ToInt64(reader.GetValue(0)), Enumerable.Range(1, columns.Count).Select(reader.GetValue).ToArray()));
        return rows;
    }

    /// <summary>복합키 대조에 함께 거는 부모 FK: 서브트리 부모 컬럼, 없으면 필수 FK, 그것도 없으면 첫 FK.</summary>
    private static ForeignKeyLink? DedupParentLink(TablePlan plan) =>
        plan.SubtreeParentColumn.Length > 0
            ? plan.ForeignKeys.FirstOrDefault(f =>
                  f.SourceColumn.Equals(plan.SubtreeParentColumn, StringComparison.OrdinalIgnoreCase))
            : plan.ForeignKeys.FirstOrDefault(f => !f.Optional) ?? (plan.ForeignKeys.Count > 0 ? plan.ForeignKeys[0] : null);

    /// <summary>
    /// 키 컬럼 조건을 붙인다. 키 값이 하나라도 비면 false(대조하지 않는다).
    /// [NAIMS-ISSUE:DEDUP-NULL-COLLAPSE] 키 값이 하나라도 비어 있으면 대조하지 않는다.
    ///   예전에는 NULL 을 그대로 조건에 넣어 "[키] IS NULL" 로 조회했는데,
    ///   그러면 키가 빈 행들끼리 서로 같은 행으로 잡혀 N 건이 1 건으로 붕괴됐다
    ///   (TRANSIENT.TR_NAME 복호 실패 → 클래스당 1건만 적재 → 그 자식 TR_FRAME 도 1벌만 남는 증상).
    ///   대조 불가일 때는 재사용하지 않고 INSERT 로 보낸다(중복이 누락보다 낫고, 경고로 드러난다).
    /// </summary>
    internal bool TryAddKeyConditions(
        TablePlan plan, IReadOnlyList<string> dedupKeys, IReadOnlyDictionary<string, string> tgtToSrc,
        IReadOnlyDictionary<string, object?> row, long srcPk,
        IReadOnlyList<TargetColumn> insertable, List<string> where, List<(string Name, object Value)> pars)
    {
        object? Resolve(string keyCol)
        {
            object? v = tgtToSrc.TryGetValue(keyCol, out var srcCol)
                ? _crypto.ResolveValue(plan.SourceTable, srcCol, row.GetValueOrDefault(srcCol), srcPk)
                : null;
            return LegacyText.NormalizeValue(v);   // [NAIMS-ISSUE:CHAR-PADDING] 대조 규칙도 LegacyText 한 곳에서만
        }

        var values = dedupKeys.Select(k => (Key: k, Val: Resolve(k))).ToList();
        var fallback = BlankKeyFallbackRule.Applies(plan, values);   // 이름이 빈 행에 한해서만 켜진다

        foreach (var (keyCol, val) in values)
        {
            var column = insertable.FirstOrDefault(c => c.Name.Equals(keyCol, StringComparison.OrdinalIgnoreCase));
            if (val is string { Length: 0 } && fallback != null)
            {
                AddEq(where, pars, keyCol, "");   // 빈 문자열끼리 대조(NULL 은 여기 오지 않는다)
                continue;
            }
            if (val is null or DBNull || (val is string es && es.Length == 0))
            {
                WarnDedupUnusable(plan, keyCol, tgtToSrc.ContainsKey(keyCol));
                return false;
            }
            AddEq(where, pars, keyCol, CompositeKeyValue(val, column));
        }

        if (fallback == null) return true;
        foreach (var extra in fallback.ExtraColumns)
        {
            var val = Resolve(extra);
            if (val is null or DBNull || (val is string es && es.Length == 0))
            {
                WarnDedupUnusable(plan, extra, tgtToSrc.ContainsKey(extra));
                return false;
            }
            var column = insertable.FirstOrDefault(c => c.Name.Equals(extra, StringComparison.OrdinalIgnoreCase));
            AddEq(where, pars, extra, CompositeKeyValue(val, column));
        }
        return true;
    }

    // Oracle double을 그대로 보내면 SQL real 저장값이 double로 승격되어 대조에 실패한다.
    // real 키만 INSERT와 같은 정밀도로 맞춘다. 빈 키 방어와 다른 타입의 대조는 유지한다.
    internal static object CompositeKeyValue(object value, TargetColumn? column) =>
        column?.DataType.Equals("real", StringComparison.OrdinalIgnoreCase) == true
            ? ScalarConverter.ConvertScalar(value, column)!
            : value;

    /// <summary>"[컬럼] = @kN" 조건을 붙인다. 값이 없으면 "IS NULL". 매개변수 이름은 붙인 순서로 매긴다.</summary>
    private static void AddEq(List<string> where, List<(string Name, object Value)> pars, string col, object? val)
    {
        if (val == null || val is DBNull) { where.Add($"[{col}] IS NULL"); return; }
        var nm = "@k" + pars.Count;
        where.Add($"[{col}] = {nm}");
        pars.Add((nm, val));
    }

    // [NAIMS-ISSUE:REBUILD-VS-KEY]
    /// <summary>
    /// 이관 대상 타겟 테이블을 FK 역순(자식 → 부모)으로 비운다.
    ///
    /// 안전 원칙 — 계획에 있는 테이블만, 역순으로, 건수를 남기고, 실패는 삼키지 않는다.
    ///   · 계획 밖 테이블은 절대 건드리지 않는다(스키마 전체 TRUNCATE 같은 짓을 하지 않는다).
    ///   · FK 위반으로 지워지지 않으면 그대로 예외를 올린다 — 계획 밖 테이블(PREC_* 등)이
    ///     이 행들을 참조하고 있다는 뜻이고, 그건 사람이 판단할 일이지 도구가 밀어붙일 일이 아니다.
    ///   · TRUNCATE 가 아니라 DELETE 를 쓴다. TRUNCATE 는 FK 가 걸린 테이블에서 실패하고,
    ///     무엇보다 트랜잭션 롤백으로 되돌리는 Trial 리허설과 어울리지 않는다.
    /// </summary>
    internal async Task ClearTargetsAsync(IReadOnlyList<TablePlan> plans, CancellationToken ct)
    {
        // [NAIMS-ISSUE:REBUILD-GUARD] 최종 방어선. UI 를 우회해 옵션이 만들어졌더라도 여기서 막힌다.
        if (_opt.RebuildBlockReason() is { } why)
            throw new InvalidOperationException("전량 재구축 거부 — " + why);

        _log($"── 전량 재구축: [{DbToDbOptions.DatabaseOf(_opt.TargetConnStr)}] 대상 타겟 비우기 (FK 역순) ──");
        long total = 0;
        // plans 는 부모 → 자식 순(위상 정렬)이므로 역순이 곧 삭제 순서다.
        // [NAIMS-ISSUE:DERIVED-CHILD-CLEAR] 산출 자식표(STD_AI_SPECTROGRAM 등)도 함께 비운다.
        //   자식표는 '계획' 이 아니라 부모 이관의 부산물이라 plans 에 없다. 그래서 재구축이
        //   제 손으로 만든 행에 제가 막혔다 — 실측: FK_STD_AI_SPECTROGRAM_SNIPPET 위반.
        //   게다가 오류 문구는 "계획 밖의 테이블(PREC_*)이 참조 중일 수 있다" 고 안내해
        //   사용자를 엉뚱한 데로 보냈다. 자식은 <부모보다 먼저> 지운다.
        async Task<int> DeleteAsync(string table)
        {
            await using var cmd = _tcn!.CreateCommand();
            if (_tx != null) cmd.Transaction = _tx;
            cmd.CommandText = $"DELETE FROM [{table}]";
            cmd.CommandTimeout = 300;
            return await cmd.ExecuteNonQueryAsync(ct);
        }

        foreach (var plan in plans.Reverse())
        {
            ct.ThrowIfCancellationRequested();
            if (_classScope != null && !_classScope.ContainsKey(plan.SourceTable)) continue;

            // 이 계획이 만들어 내는 자식표를 먼저 → 그 다음 본 표
            var order = plan.DerivedChild is { } dc
                ? new[] { dc.TargetTable, plan.TargetTable }
                : new[] { plan.TargetTable };

            foreach (var table in order)
            {
                int n;
                try { n = await DeleteAsync(table); }
                catch (SqlException ex)
                {
                    _log($"  !! {table} 비우기 실패 — {ex.Message.Split('\n')[0]}");
                    throw new InvalidOperationException(
                        $"전량 재구축 중 [{table}] 을 비우지 못했습니다. " +
                        "이관 계획 밖의 테이블(PREC_* 등)이 이 행들을 참조하고 있을 수 있습니다. " +
                        "오류 본문의 제약 이름과 테이블을 보고 그 참조를 먼저 정리하거나, " +
                        "재구축 대신 멱등 모드로 진행하세요.", ex);
                }
                if (n > 0) { _log($"  · {table}: {n:N0}행 삭제"); total += n; }
            }
        }
        _log($"── 비우기 완료: 총 {total:N0}행 ──");
    }

    /// <summary>
    /// 타겟에서 부모별 "이미 있는 자식 수"를 읽는다(부모 단위 멱등 판정용).
    /// 실행 전 상태 스냅샷이라, 같은 실행에서 새로 넣는 형제 행에는 영향을 주지 않는다.
    /// [NAIMS-ISSUE:PARTIAL-SKIP-LOSS] 예전에는 "자식이 있는 부모" 집합만 봐서
    /// 일부 자식이 실패한 채 커밋되면 재실행에서 영구 누락됐다. 이제 개수를 세어
    /// 소스보다 부족하면 호출부가 경고를 남긴다.
    /// 조회 실패는 삼키지 않는다 — 빈 결과로 진행하면 무통보 전량 중복이 되기 때문.
    /// </summary>
    internal async Task<Dictionary<long, ChildStat>> LoadParentChildCountsAsync(
        string targetTable, string parentFkColumn, CancellationToken ct)
    {
        var map = new Dictionary<long, ChildStat>();
        await using var cmd = _tcn!.CreateCommand();
        if (_tx != null) cmd.Transaction = _tx;
        // MIN(RECORD_ID) 는 COUNT=1 일 때만 의미가 있다(그 한 건이 곧 그 행).
        cmd.CommandText =
            $"SELECT [{parentFkColumn}], COUNT(*), MIN(RECORD_ID) FROM [{targetTable}] " +
            $"WHERE [{parentFkColumn}] IS NOT NULL GROUP BY [{parentFkColumn}]";
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            if (!r.IsDBNull(0))
                map[Convert.ToInt64(r.GetValue(0))] = new ChildStat(
                    Convert.ToInt64(r.GetValue(1)),
                    r.IsDBNull(2) ? 0 : Convert.ToInt64(r.GetValue(2)));
        return map;
    }

    /// <summary>
    /// 링크(매핑) 테이블에 같은 FK 조합의 행이 이미 있는지 확인한다.
    /// 부모가 하나라도 재매핑 안 되면(이번에 안 옮겨진 부모) false 를 돌려주고,
    /// INSERT 단계에서 FK 미해결로 스킵되게 둔다.
    /// </summary>
    internal async Task<bool> LinkExistsAsync(
        TablePlan plan, IReadOnlyDictionary<string, object?> row, CancellationToken ct)
    {
        var where = new List<string>();
        var pars = new List<(string Name, object Value)>();
        int pn = 0;
        foreach (var fk in plan.ForeignKeys)
        {
            var val = _ids.Translate(fk.ParentSourceTable, row.GetValueOrDefault(fk.SourceColumn));
            if (val == null) return false;   // 부모 미해결 → 대조 불가
            var nm = "@f" + pn++;
            where.Add($"[{fk.TargetColumn}] = {nm}");
            pars.Add((nm, val.Value));
        }
        if (where.Count == 0) return false;

        await using var cmd = _tcn!.CreateCommand();
        if (_tx != null) cmd.Transaction = _tx;
        cmd.CommandText = $"SELECT TOP 1 1 FROM [{plan.TargetTable}] WHERE {string.Join(" AND ", where)}";
        foreach (var (nm, v) in pars)
        {
            var p = cmd.CreateParameter(); p.ParameterName = nm; p.Value = v; cmd.Parameters.Add(p);
        }
        var r = await cmd.ExecuteScalarAsync(ct);
        return r != null && r != DBNull.Value;
    }

    /// <summary>타겟 행에서 지정한 컬럼들만 읽는다(충돌 대조용).</summary>
    internal async Task<Dictionary<string, object?>?> ReadTargetRowAsync(
        string table, IReadOnlyList<string> cols, long recordId, CancellationToken ct)
    {
        await using var cmd = _tcn!.CreateCommand();
        if (_tx != null) cmd.Transaction = _tx;
        cmd.CommandText = $"SELECT {string.Join(", ", cols.Select(c => "[" + c + "]"))} " +
                          $"FROM [{table}] WHERE RECORD_ID = @rid";
        cmd.Parameters.AddWithValue("@rid", recordId);
        cmd.CommandTimeout = 60;

        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < r.FieldCount; i++)
            map[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
        return map;
    }

    /// <summary>
    /// 한 행을 실제 INSERT 하고 IDENTITY 로 채번된 신규 RECORD_ID 를 돌려준다.
    /// OUTPUT INSERTED.RECORD_ID 로 채번값을 회수하며, 값은 @p0..@pN 파라미터로 바인딩한다.
    /// 부작용: 타겟 DB 에 실제 쓰기(주어진 트랜잭션 안에서 실행).
    /// </summary>
    /// <param name="cn">공유 타겟 연결.</param>
    /// <param name="tx">트랜잭션(Trial·Commit). null 이면 자동 커밋 컨텍스트.</param>
    /// <param name="table">타겟 테이블명.</param>
    /// <param name="cols">삽입 컬럼명 목록.</param>
    /// <param name="vals">컬럼과 대응하는 값 목록(null 은 DBNull 로 치환).</param>
    /// <param name="ct">취소 토큰.</param>
    /// <returns>새로 채번된 RECORD_ID.</returns>
    internal static async Task<long> ExecInsertAsync(
        SqlConnection cn, SqlTransaction? tx, string table,
        IReadOnlyList<string> cols, IReadOnlyList<object?> vals, CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.Append("INSERT INTO [").Append(table).Append("] (");
        sb.Append(string.Join(", ", cols.Select(c => "[" + c + "]")));
        sb.Append(") OUTPUT INSERTED.RECORD_ID VALUES (");
        sb.Append(string.Join(", ", cols.Select((_, i) => "@p" + i)));
        sb.Append(");");

        await using var cmd = cn.CreateCommand();
        cmd.CommandText = sb.ToString();
        if (tx != null) cmd.Transaction = tx;
        for (int i = 0; i < vals.Count; i++)
        {
            // [NAIMS-ISSUE:CHAR-PADDING] 타겟 DB 로 값이 나가는 <b>마지막 문</b>.
            //   이 도구의 모든 INSERT(부모 행·산출 자식 행)가 여기를 지난다. 앞단(소스 읽기·
            //   ConvertScalar)에서 이미 정규화되지만, 값 결정 분기가 하나 늘 때마다 우회로가
            //   하나 생기는 구조를 두지 않으려고 여기서 한 번 더 건다 — 비용은 타입 검사 한 번이다.
            var p = cmd.Parameters.AddWithValue("@p" + i, LegacyText.NormalizeValue(vals[i]) ?? DBNull.Value);
            // [찾기:시각정밀도] 같은 이유로 시각 타입도 여기서 고정한다 — 타입을 비우면
            //   DateTime 이 SqlDbType.DateTime 으로 추론돼 datetime2(7) 열에 1/300초로 깎여 들어간다(SqlTime).
            SqlTime.CoerceDateTime2(p);
        }
        var id = await cmd.ExecuteScalarAsync(ct);
        return Convert.ToInt64(id);
    }
}
