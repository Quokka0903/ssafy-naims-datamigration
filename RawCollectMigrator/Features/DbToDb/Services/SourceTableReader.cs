using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Infrastructure;
using static RawCollectMigrator.Features.DbToDb.Services.DbValue;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 이관할 소스 테이블을 읽는다(<see cref="DbToDbExecutor"/> 에서 분리).
/// 컬럼 목록, 복호화 SELECT 로 읽은 행, 자연키 재사용 선점(소스 키 ↔ 타겟 키 대조).
/// </summary>
internal sealed class SourceTableReader
{
    private readonly DbToDbOptions _opt;
    private readonly Action<string> _log;
    private readonly CryptoContext _crypto;
    private readonly IdRemapper _ids;
    private readonly SqlConnection? _tcn;
    private readonly SqlTransaction? _tx;

    /// <param name="opt">이관 옵션(소스 종류 · 접속).</param>
    /// <param name="log">진행 로그 싱크.</param>
    /// <param name="crypto">복호화 상태.</param>
    /// <param name="ids">소스 PK → 타겟 RECORD_ID 매핑(재사용 선점 결과를 기록).</param>
    /// <param name="tcn">공유 타겟 연결(재사용 선점의 타겟 키 조회).</param>
    /// <param name="tx">Trial · Commit 트랜잭션.</param>
    internal SourceTableReader(DbToDbOptions opt, Action<string> log, CryptoContext crypto, IdRemapper ids,
                               SqlConnection? tcn, SqlTransaction? tx)
    {
        _opt = opt;
        _log = log;
        _crypto = crypto;
        _ids = ids;
        _tcn = tcn;
        _tx = tx;
    }
    /// <summary>
    /// 이 테이블이 현재 소스 종류에서 복호화가 필요한지.
    /// plan.NeedsDecryption 은 MsSQL 기준 고정이라 Oracle 소스에서는 틀린다
    /// (소스별 암호화 컬럼 목록이 다르므로 CryptoContext.RequiresDecryption 에 소스 종류를 넘겨 판정한다.
    ///  Oracle 도 CLASSES/VESSEL_DATA/ACTIVE_SONAR/TRANSIENT 이름 전량이 RAW 암호화다 —
    ///  "ACTIVE_SONAR/TRANSIENT 는 평문"이라던 기존 주석은 DDL 덤프 오판독이라 정정).
    /// </summary>
    internal bool NeedsDecryption(TablePlan plan) =>
        _opt.UseDecryption &&   // [찾기:복호토글] OFF 면 원문 그대로라 복호화 필요 없음(차단 안 함)
        CryptoContext.RequiresDecryption(_opt.SourceKind, plan.SourceTable);

    // ── 소스 읽기 ──────────────────────────────────────────────────
    /// <summary>
    /// 소스 테이블의 컬럼 메타(이름·타입·길이·NULL 허용)를 소스 종류별 INFORMATION_SCHEMA 쿼리로 읽는다.
    /// 부작용: 소스 DB 에 별도 읽기 연결을 열고 닫는다.
    /// </summary>
    /// <param name="table">조회할 소스 테이블명.</param>
    /// <param name="ct">취소 토큰.</param>
    /// <returns>컬럼 메타 목록(순서 보존). 읽지 못하면 빈 목록.</returns>
    internal async Task<List<ColumnInfo>> LoadSourceColumnsAsync(string table, CancellationToken ct)
    {
        var list = new List<ColumnInfo>();
        await using var cn = DbProvider.CreateConnection(_opt.SourceKind, _opt.SourceMode, _opt.SourceConnStr);
        await cn.OpenAsync(ct);
        await using var cmd = cn.CreateCommand();
        cmd.CommandText = DbProvider.ColumnsSql(_opt.SourceKind, _opt.SourceMode);
        var p = cmd.CreateParameter();
        p.ParameterName = DbProvider.ParamMarker(_opt.SourceKind, _opt.SourceMode, "t");
        p.Value = table;
        cmd.Parameters.Add(p);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        int ord = 0;
        while (await r.ReadAsync(ct))
        {
            list.Add(new ColumnInfo
            {
                Name = Convert.ToString(r.GetValue(0)) ?? "",
                DataType = Convert.ToString(r.GetValue(1)) ?? "",
                MaxLength = r.IsDBNull(2) ? 0 : Convert.ToInt32(r.GetValue(2)),
                Nullable = Convert.ToString(r.GetValue(3)) ?? "",
                Ordinal = ++ord,
            });
        }
        return list;
    }

    /// <summary>
    /// 소스 테이블의 행을 읽어 (컬럼명→값) 딕셔너리 목록으로 돌려준다.
    /// 각 컬럼은 <see cref="CryptoContext.SelectExpression"/> 로 SELECT 식을 만들어 암호화 컬럼은
    /// 복호화되어 나온다. MaxRowsPerTable 설정 시 상위 N행만, MsSQL 은 WITH(NOLOCK) 로 읽는다.
    /// </summary>
    /// <param name="cn">이미 열린 소스 연결(복호화 키가 필요하면 호출 전 열려 있어야 함).</param>
    /// <param name="kind">소스 DB 종류(MsSQL/Oracle) — SQL 방언 분기.</param>
    /// <param name="table">소스 테이블명.</param>
    /// <param name="cols">읽을 컬럼 메타 목록(SELECT 식 생성에 사용).</param>
    /// <param name="ct">취소 토큰.</param>
    /// <returns>행 목록. 각 행은 대소문자 무시 컬럼명 키의 딕셔너리(NULL 은 null).</returns>
    internal async Task<List<Dictionary<string, object?>>> ReadSourceRowsAsync(
        DbConnection cn, DbProviderKind kind, string table, IReadOnlyList<ColumnInfo> cols, CancellationToken ct)
    {
        var exprs = cols.Select(c => _crypto.SelectExpression(kind, table, c));
        string colList = string.Join(", ", exprs);
        string quoted = DbProvider.QuoteIdent(kind, table);
        string sql = _opt.MaxRowsPerTable > 0
            ? DbProvider.TopRowsSql(kind, quoted, colList, _opt.MaxRowsPerTable)
            : (kind == DbProviderKind.Oracle
                ? $"SELECT {colList} FROM {quoted}"
                : $"SELECT {colList} FROM {quoted} WITH (NOLOCK)");

        var result = new List<Dictionary<string, object?>>();
        await using var cmd = cn.CreateCommand();
        cmd.CommandText = sql;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var d = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < r.FieldCount; i++)
                // [NAIMS-ISSUE:CHAR-PADDING] 소스 값이 이 도구 안으로 들어오는 <b>유일한</b> 문
                //   — 레거시 char(N) 고정폭 패딩은 여기서 끝난다. 여기서 떼면 이후 모든 경로
                //   (INSERT 값 결정·dedup 키 대조·자연키 재사용·미리보기)가 같은 값을 본다.
                //   INSERT 문마다 TrimEnd 를 붙이는 방식은 한 군데만 빠뜨려도 오염이 되살아난다.
                d[r.GetName(i)] = r.IsDBNull(i) ? null : LegacyText.NormalizeValue(r.GetValue(i));
            result.Add(d);
        }
        return result;
    }

    /// <summary>
    /// 자연키 재사용 정책의 사전 선점. 소스의 (PK, 자연키) 목록을 읽어, 타겟에 이미 있는 같은 자연키의
    /// 기존 RECORD_ID 를 IdRemapper(_ids) 에 선점 등록한다 → 이후 이관 시 해당 행은 INSERT 없이 재사용.
    /// 부작용: 소스 DB 읽기 연결을 열고(암호화 시 복호화 키 개폐), 타겟은 공유 연결로 기존 행을 대조한다.
    /// </summary>
    /// <param name="plan">재사용 대상 테이블 규칙(소스/타겟 자연키 컬럼 포함).</param>
    /// <param name="srcCols">소스 컬럼 메타(자연키 컬럼의 복호화 SELECT 식 생성에 사용).</param>
    /// <param name="ct">취소 토큰.</param>
    internal async Task SeedReuseAsync(TablePlan plan, IReadOnlyList<ColumnInfo> srcCols, CancellationToken ct)
    {
        // 소스 (pk, 자연키) 목록
        var pairs = new List<(long, string)>();
        await using (var scn = DbProvider.CreateConnection(_opt.SourceKind, _opt.SourceMode, _opt.SourceConnStr))
        {
            await scn.OpenAsync(ct);
            if (NeedsDecryption(plan)) await _crypto.OpenKeyAsync(scn, ct);
            var keyCol = srcCols.FirstOrDefault(c =>
                c.Name.Equals(plan.SourceKeyColumn, StringComparison.OrdinalIgnoreCase));
            string keyExpr = keyCol != null
                ? _crypto.SelectExpression(_opt.SourceKind, plan.SourceTable, keyCol)
                : DbProvider.QuoteColumn(_opt.SourceKind, plan.SourceKeyColumn);
            string pkq = DbProvider.QuoteColumn(_opt.SourceKind, plan.SourcePk);
            string q = DbProvider.QuoteIdent(_opt.SourceKind, plan.SourceTable);
            await using var cmd = scn.CreateCommand();
            cmd.CommandText = $"SELECT {pkq}, {keyExpr} FROM {q}";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                // [NAIMS-ISSUE:CHAR-PADDING] 자연키도 소스에서 직접 읽는 별도 경로다.
                //   여기서 정규화하지 않으면 "ASW␣␣␣" 와 "ASW" 가 다른 키로 잡혀
                //   이미 있는 행을 못 찾고 중복 INSERT 된다.
                pairs.Add((ToLong(r.IsDBNull(0) ? null : r.GetValue(0)),
                           r.IsDBNull(1) ? "" : LegacyText.Normalize(Convert.ToString(r.GetValue(1)))));
            if (NeedsDecryption(plan)) await _crypto.CloseKeyAsync(scn, ct);
        }

        // 재사용 대조는 커밋된 기존 행을 읽으므로 공유 타겟 연결(트랜잭션 밖 읽기)로 처리한다.
        int matched = await _ids.SeedFromTargetAsync(
            _tcn!, plan.SourceTable, plan.TargetTable, plan.TargetKeyColumn, pairs, _tx, ct);
        if (matched > 0) _log($"    재사용 대조: 기존 {matched}건 선점");
    }
}
