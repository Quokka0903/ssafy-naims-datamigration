using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Models.Rules;
using static RawCollectMigrator.Features.DbToDb.Services.DbValue;
using static RawCollectMigrator.Features.DbToDb.Services.ScalarConverter;
using static RawCollectMigrator.Features.DbToDb.Services.TargetColumnRules;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 소스 한 행을 타겟 INSERT 의 컬럼 · 값 목록으로 바꾼다(<see cref="DbToDbExecutor"/> 에서 분리).
/// 컬럼마다 규칙(mapping_rules.json) · 직접 매핑 · FK 치환 · 세대 값 변환 · 기본값 순으로 값을 정하고,
/// 정할 수 없으면 <see cref="RowSkip"/> 으로 그 행을 건너뛰게 한다.
/// 실행 한 번 동안 쓰는 객체다. 경고는 테이블 · 컬럼당 한 번만 남긴다.
/// </summary>
internal sealed class InsertValueBuilder
{
    private readonly DbToDbOptions _opt;
    private readonly Action<string> _log;
    private readonly CryptoContext _crypto;
    private readonly IdRemapper _ids;
    private readonly TargetProfile _profile;
    private readonly SnippetContentProvider? _snips;

    /// <param name="opt">이관 옵션.</param>
    /// <param name="log">진행 로그 싱크.</param>
    /// <param name="crypto">복호화 상태(이름 컬럼 복호 SELECT 결과 해석).</param>
    /// <param name="ids">소스 PK → 타겟 RECORD_ID 매핑(FK 치환).</param>
    /// <param name="profile">타겟 스키마 세대 프로필(값 변환).</param>
    /// <param name="snips">스니펫 · 영상 파일 제공자(없으면 파일 파생 컬럼을 채우지 못한다).</param>
    internal InsertValueBuilder(DbToDbOptions opt, Action<string> log, CryptoContext crypto,
                                IdRemapper ids, TargetProfile profile, SnippetContentProvider? snips)
    {
        _opt = opt;
        _log = log;
        _crypto = crypto;
        _ids = ids;
        _profile = profile;
        _snips = snips;
    }

    /// <summary>현재 이관 중인 테이블의 결과 객체(경고 카운터 누적용). 테이블마다 갱신된다.</summary>
    internal TableResult? CurrentResult { get; set; }
    private const long UsPerDay = 86_400_000_000L;

    private const long MsPerDay = 86_400_000L;

    private readonly HashSet<string> _todWarned = new(StringComparer.Ordinal);

    // [찾기:음원구간] 아래 단위 변환(초→ms·µs)이 겨냥했던 타겟 열 A_START/END_MILLISEC·MICROSEC 는
    //   2026-11-05 에 삭제됐고, SSOT 규칙표에 ×1000·µs 문구를 쓰는 규칙은 현재 없다. 기계는 남겨 두지만
    //   시각 열에는 더 닿지 않는다 — 음원 구간 시각은 SnippetContentProvider 가 절대 시각으로 낸다.
    // [NAIMS-ISSUE:TIME-OF-DAY-UNIT] A_START_MICROSEC 은 "자정 이후" 마이크로초다(Unix 시각 아님).
    //   정본 근거: AIATUSW GramForPreciseSSEventSpectroGramViewModel.cs:924
    //     n64StartMicroSec = Hour*3600000000 + Minute*60000000 + Second*1000000 + Millisecond*1000
    //   전시는 new DateTime(µs * 10) 으로 되읽으므로, Unix 초(예: 1204703084)를 ×1e6 하면
    //   서기 39년쯤으로 찍히고 시간축이 통째로 깨진다. 그런데 INSERT 는 멀쩡히 성공한다 —
    //   bigint 에 다 들어가기 때문. 그래서 게이트도 못 잡는다. 여기서 범위로 잡아 드러낸다.
    // [NAIMS-ISSUE:TIME-SENTINEL] 레거시는 "값 없음" 을 int.MaxValue(2,147,483,647) 로 적었다.
    //   실측: AI_SNIPPET 3건 중 1건이 그 값이고, 나머지는 67684·71199(자정 이후 초)로 정상이다.
    //   그대로 ×1e6 하면 2.1e15µs 가 들어가 전시 시간축이 통째로 깨진다. 컬럼이 NOT NULL 이라
    //   NULL 을 넣을 수도 없으므로 0(자정)으로 정규화하고 건수를 남긴다 — 조용히 버리지 않는다.
    private const long LegacyUnsetSeconds = int.MaxValue;

    private readonly HashSet<string> _sentinelWarned = new(StringComparer.Ordinal);

    /// <summary>값 변환 경고를 테이블·컬럼당 1회만 남긴다.</summary>
    private readonly HashSet<string> _valueXformWarned = new(StringComparer.Ordinal);

    /// <summary>레거시 '값 없음' 센티넬을 0 으로 정규화한다.</summary>
    private long NormalizeTimeOfDay(TablePlan plan, string column, long seconds)
    {
        if (seconds != LegacyUnsetSeconds && seconds >= 0) return seconds;
        if (CurrentResult != null) CurrentResult.TimeOfDayRangeWarnings++;
        if (_sentinelWarned.Add($"{plan.TargetTable}.{column}"))
            _log($"    ! {plan.TargetTable}.{column}: 소스 값이 {seconds:N0} — 레거시 '값 없음' 센티넬로 보고 " +
                 "0(자정)으로 적재합니다. 원래 시각은 소스에 없습니다.");
        return 0;
    }

    /// <summary>변환된 시각 값이 하루 범위를 넘으면 경고한다(소스 단위 오해 의심). 값 자체는 바꾸지 않는다.</summary>
    private void CheckTimeOfDay(TablePlan plan, string column, object? value, long perDay, string unit)
    {
        if (value is not long v || v < 0 || v <= perDay) return;
        if (CurrentResult != null) CurrentResult.TimeOfDayRangeWarnings++;
        if (!_todWarned.Add($"{plan.TargetTable}.{column}")) return;
        _log($"    ! {plan.TargetTable}.{column}: 변환값 {v:N0}{unit} 이 하루({perDay:N0}{unit})를 넘습니다. " +
             "이 컬럼은 '자정 이후' 시각 규약이라, 소스가 Unix 초였다면 시간축이 깨집니다 — " +
             "소스 컬럼 단위를 확인하세요.");
    }

    // [찾기:고아해결] 해결 창이 쓸 목록. 실제로 스킵되는 순간에만 남긴다 —
    //   0 센티넬이 정상 처리되는 행(nullable·0 허용)까지 담으면 목록이 결정할 것 없는 행으로 뒤덮인다
    //   (실측: PULSES 의 빈 세그먼트 슬롯 148건이 그렇게 올라왔다).
    private void NoteUnresolved(long srcPk, ForeignKeyLink fk, long rawId, string reason)
    {
        if (CurrentResult == null) return;
        if (CurrentResult.UnresolvedFks.Any(u => u.SourcePk == srcPk && u.FkColumn == fk.SourceColumn)) return;
        CurrentResult.UnresolvedFks.Add((srcPk, fk.SourceColumn, fk.ParentSourceTable, rawId, reason));
    }

    // ── INSERT 한 행 구성 ──────────────────────────────────────────
    /// <summary>
    /// 소스 행 하나를 타겟 INSERT 의 (컬럼목록, 값목록)으로 구성한다.
    /// 삽입 가능 타겟 컬럼마다 <see cref="TryResolve"/> 로 값을 결정하고, false 인 컬럼은
    /// 생략(DB 기본값 사용)한다. NOT NULL 인데 값이 없으면 <see cref="RowSkip"/> 로 이 행을 스킵한다.
    /// </summary>
    /// <param name="plan">이 테이블 이관 규칙.</param>
    /// <param name="insertable">IDENTITY 등을 제외한 삽입 가능 타겟 컬럼 목록.</param>
    /// <param name="tgtToSrc">타겟 컬럼명 → 소스 컬럼명 매핑(실매핑된 것만).</param>
    /// <param name="row">소스 행(컬럼명→값).</param>
    /// <param name="srcPk">소스 PK 값(오류 메시지·값 해석에 사용).</param>
    /// <returns>INSERT 에 넣을 컬럼명 목록과 대응 값 목록. 빈 목록이면 넣을 것이 없음.</returns>
    internal (List<string> cols, List<object?> vals) BuildInsert(
        TablePlan plan, IReadOnlyList<TargetColumn> insertable,
        IReadOnlyDictionary<string, string> tgtToSrc,
        IReadOnlyDictionary<string, object?> row, long srcPk)
    {
        var cols = new List<string>();
        var vals = new List<object?>();
        var fkByTarget = plan.ForeignKeys.ToDictionary(f => f.TargetColumn, StringComparer.OrdinalIgnoreCase);

        foreach (var tc in insertable)
        {
            var name = tc.Name;
            bool has = TryResolve(plan, tc, tgtToSrc, fkByTarget, row, srcPk, out var value);
            if (!has) continue;                    // 생략(DB 기본값 사용)

            // [NAIMS-ISSUE:DBNULL-TYPE-INFER] "값 없음" 은 DBNull 로 <보내지 않고> 컬럼을 뺀다.
            //   컬럼을 빼는 것과 NULL 을 넣는 것은 결과가 같지만, 형식 추론 문제가 사라진다:
            //   AddWithValue(DBNull.Value) 는 SqlDbType 을 NVarChar 로 추정하는데,
            //   대상이 varbinary 면 "nvarchar 를 varbinary 로 암시적 변환할 수 없습니다" 로 터진다.
            //   실측 2026-08-19: 국기 없는 국가 1건(COUNTRY_ID=100000001)이 이 이유로 스킵됐다.
            //   값이 있을 때만 실어 보내면, 컬럼 형식을 몰라도 늘 옳다.
            if (value is DBNull) value = null;
            if (value == null)
            {
                if (tc.IsNullable || tc.HasDefault) continue;
                throw new RowSkip($"{name} 은 NOT NULL 인데 값이 없음", SkipKind.NotNull);
            }

            cols.Add(name);
            vals.Add(value);
        }
        return (cols, vals);
    }

    // [NAIMS-ISSUE:INSERT-VALUE-RESOLVE] 컬럼값 결정 우선순위·미선언 FK 방어
    /// <summary>타겟 컬럼 하나의 값을 규칙 우선순위로 결정한다. false = INSERT 목록에서 생략.</summary>
    private bool TryResolve(
        TablePlan plan, TargetColumn tc,
        IReadOnlyDictionary<string, string> tgtToSrc,
        IReadOnlyDictionary<string, ForeignKeyLink> fkByTarget,
        IReadOnlyDictionary<string, object?> row, long srcPk, out object? value)
    {
        value = null;
        var table = plan.TargetTable;
        var name = tc.Name;

        // 0) 삭제 예정(숨김) 컬럼: nullable 이면 생략, NOT NULL 이면 placeholder 로 채운다.
        if (MigrationRules.IsHidden(table, name))
        {
            if (tc.IsNullable || tc.HasDefault) return false;
            value = ZeroFor(tc);
            return true;
        }

        // 1) 외래키 → 부모 새 RECORD_ID
        if (fkByTarget.TryGetValue(name, out var fk))
        {
            value = ResolveForeignKey(plan, tc, fk, row, srcPk);
            return true;
        }

        // 2) 타겟 컬럼별 규칙 (COLUMN_RULES)
        var cr = MigrationRules.ColumnRule(table, name);
        if (cr != null)
            return ResolveColumnRule(plan, tc, cr, tgtToSrc, row, srcPk, out value);

        // 3) 고정 기본값 (HAS_CLUTTER=0 등)
        var fd = MigrationRules.FixedDefault(table, name);
        if (fd != null) { value = ConvertScalar(fd, tc); return true; }

        // 4) STD_CLASSES 신규 컬럼 임시 -1
        if (IsClassesFillTarget(table, tc, tgtToSrc))
        {
            value = -1;
            return true;
        }

        // 안전장치: 선언되지 않은 FK(REF_*_ID)를 원본 값으로 복사하면 안 된다(재매핑 누락).
        //   plan.ForeignKeys 에 없으면 데이터 오염을 막기 위해 행을 스킵/생략한다.
        if (IsRefIdColumn(name))
        {
            if (tc.IsNullable || tc.HasDefault) return false;
            throw new RowSkip($"{name} 은 미선언 FK — MigrationPlan.ForeignKeys 에 추가 필요", SkipKind.FkUndeclared);
        }

        // 5) 일반 매핑 (소스 컬럼 → 타겟)
        if (tgtToSrc.TryGetValue(name, out var srcCol))
        {
            value = ResolveMapped(plan, tc, srcCol, row, srcPk);
            return true;
        }

        // 6) ~ 7) 소스에 대응이 없는 타겟 전용 컬럼
        return ResolveTargetOnly(plan, tc, row, out value);
    }

    /// <summary>STD_CLASSES 의 신규 수치 컬럼 중 소스에 대응이 없어 임시값(-1)으로 채우는 컬럼인지.</summary>
    private static bool IsClassesFillTarget(
        string targetTable, TargetColumn tc, IReadOnlyDictionary<string, string> tgtToSrc) =>
        targetTable.Equals("STD_CLASSES", StringComparison.OrdinalIgnoreCase)
        && !tgtToSrc.ContainsKey(tc.Name)
        && MigrationRules.IsClassesFillColumn(tc.Name)
        && IsNumeric(tc) && !IsSystemColumn(tc.Name);

    /// <summary>
    /// 복합키의 부모 조건. 참조 없음(0/NULL)은 INSERT와 같은 제약·센티넬 규칙으로 대조한다.
    /// 양수 부모의 매핑 부재는 서로 다른 고아 행을 합칠 수 있어 종전처럼 대조하지 않는다.
    /// </summary>
    internal bool TryResolveCompositeParent(
        TablePlan plan, TargetColumn? tc, ForeignKeyLink fk,
        IReadOnlyDictionary<string, object?> row, long srcPk, out object? value)
    {
        value = null;
        if (tc == null || MigrationRules.IsHidden(plan.TargetTable, tc.Name)) return false;
        var raw = row.GetValueOrDefault(fk.SourceColumn);
        if (_ids.Translate(fk.ParentSourceTable, raw) is { } mapped)
        {
            value = mapped;
            return true;
        }
        if (ToLong(raw) > 0) return false;
        try { value = ResolveForeignKey(plan, tc, fk, row, srcPk); }
        catch (RowSkip) { return false; } // INSERT 단계가 기존 사유로 스킵한다.
        // NULL은 INSERT에서 생략된다. DEFAULT가 있으면 실제 저장값을 단정할 수 없다.
        return !(value is null or DBNull && tc.HasDefault);
    }

    /// <summary>외래키 컬럼 값: 사람이 정한 부모 → 부모의 새 RECORD_ID → '참조 없음'/부모 부재 처리 순.</summary>
    private object ResolveForeignKey(
        TablePlan plan, TargetColumn tc, ForeignKeyLink fk, IReadOnlyDictionary<string, object?> row, long srcPk)
    {
        var raw = row.GetValueOrDefault(fk.SourceColumn);
        long rawId = ToLong(raw);
        var t = _ids.Translate(fk.ParentSourceTable, raw);

        if (TryManualParent(plan, fk, srcPk, out var manualParent)) return manualParent;
        if (t != null) return t.Value;
        return UnresolvedParentValue(tc, fk, rawId, srcPk);
    }

    /// <summary>
    /// [NAIMS-ISSUE:MANUAL-FK] 사람이 미리 정해 둔 부모가 있으면 그것이 최우선이다.
    ///   기계가 못 푸는 것을 사람이 이미 판단해 준 값이므로, 자동 판정보다 앞선다.
    ///   값이 0 이면 "이 행은 버린다" 는 명시적 결정 — 조용한 누락과 구분해 사유를 남긴다.
    /// </summary>
    private bool TryManualParent(TablePlan plan, ForeignKeyLink fk, long srcPk, out object value)
    {
        value = 0L;
        if (_opt.ManualFkMap.Count == 0 ||
            !_opt.ManualFkMap.TryGetValue(
                DbToDbOptions.ManualFkKey(plan.SourceTable, srcPk, fk.SourceColumn), out var manual))
            return false;

        if (manual <= 0)
            throw new RowSkip(
                $"{fk.SourceColumn}→{fk.ParentSourceTable}: 사용자가 '버림'으로 지정한 행",
                SkipKind.ManualDiscard);

        // [NAIMS-ISSUE:MANUAL-FK] 저장된 값은 타겟 RECORD_ID 가 아니라 <b>소스 부모 PK</b> 다.
        //   타겟 RECORD_ID 는 IDENTITY 라 전량 재구축할 때마다 새로 매겨진다 —
        //   그걸 저장하면 다음 재구축에서 엉뚱한 부모를 가리킨다(조용히, 그리고 확실하게).
        //   소스 PK 는 변하지 않으므로 일반 FK 와 똑같이 IdRemapper 로 치환한다.
        var mapped = _ids.Translate(fk.ParentSourceTable, manual);
        if (mapped is { } mid) { value = mid; return true; }
        throw new RowSkip(
            $"{fk.SourceColumn}→{fk.ParentSourceTable}: 지정한 부모({manual})가 이번 실행에 이관되지 않았습니다",
            SkipKind.FkParentMissing);
    }

    /// <summary>부모의 새 RECORD_ID 를 못 찾은 FK: 넣을 수 있는 값(0 · NULL)을 돌려주거나 사유를 붙여 행을 건너뛴다.</summary>
    private object UnresolvedParentValue(TargetColumn tc, ForeignKeyLink fk, long rawId, long srcPk)
    {
        var name = tc.Name;

        // 소스 값이 0/빈값 = 레거시의 "참조 없음" sentinel.
        if (rawId <= 0)
        {
            // FK 제약이 없거나, 부모에 0번 "참조 없음" 센티넬 행이 있으면 0 을 그대로 둔다.
            if (tc.AllowsZeroReference) return 0L;
            // 부모에 0번 행이 없으면 0 은 FK 위반이다.
            if (tc.IsNullable) return DBNull.Value;
            NoteUnresolved(srcPk, fk, rawId, "참조 없음(0)");
            throw new RowSkip(
                $"{fk.SourceColumn}=0(참조 없음)인데 {name} 은 NOT NULL 이고 " +
                $"{tc.FkParentTable} 에 0번 행이 없음 — 넣을 수 있는 값이 없음",
                SkipKind.FkZeroSentinel);
        }

        // 부모를 못 찾음. NULL 을 허용하는 선택적 FK 만 비워 두고 넘어간다.
        if (fk.Optional && tc.IsNullable) return DBNull.Value;

        // [NAIMS-ISSUE:REUSED-PARENT-NO-ID] 부모가 이번 실행에서 '재사용' 으로 판정됐다면
        //   부모는 타겟에 분명히 있다 — 우리가 그 RECORD_ID 를 모를 뿐이다. 소스 고아 FK 와
        //   구분해 사유·문구를 달리한다(조치가 다르므로).
        bool parentReused = _ids.WasReused(fk.ParentSourceTable, rawId);
        NoteUnresolved(srcPk, fk, rawId, parentReused ? "부모 ID 미상" : "부모 없음");
        var kind = parentReused ? SkipKind.FkParentIdUnknown : SkipKind.FkParentMissing;
        var why = parentReused
            ? $"FK {fk.SourceColumn}→{fk.ParentSourceTable} 부모는 타겟에 있으나 RECORD_ID 를 알 수 없음 " +
              $"(부모가 '부모단위 스킵' 으로 재사용됐고 식별 키가 없음)"
            : $"FK {fk.SourceColumn}→{fk.ParentSourceTable} 부모 미이관";
        if (fk.Optional) why += $" (선택적이지만 {name} 은 NOT NULL)";
        throw new RowSkip(why, kind);
    }

    /// <summary>일반 매핑 컬럼 값: 복호화 → 값 변환, 비었는데 NOT NULL 인 파일명 컬럼은 파일 제공자에 맡긴다.</summary>
    private object? ResolveMapped(
        TablePlan plan, TargetColumn tc, string srcCol, IReadOnlyDictionary<string, object?> row, long srcPk)
    {
        var table = plan.TargetTable;
        var name = tc.Name;
        var raw = row.GetValueOrDefault(srcCol);
        raw = _crypto.ResolveValue(plan.SourceTable, srcCol, raw, srcPk);
        var value = TransformMapped(plan, name, raw, tc);

        // [NAIMS-ISSUE:EMPTY-ON-MISSING] 소스가 비었는데 타겟이 NOT NULL 인 파일명 컬럼은
        //   제공자에게 넘긴다. 제공자는 "없으면 빈 문자열" 이라는 같은 정책을 이미 쓴다.
        //   실측 2026-08-19: 짝이 없는 AI 스니펫 3건(ai_53137632 등 — grm 만 있고 wav 없음)이
        //   AUDIO_FILE_NAME NOT NULL 위반으로 전부 스킵됐다. Oracle 은 '' 를 NULL 로 저장하므로
        //   "wav 가 없다" 는 사실이 그대로 NULL 이 되어 올라온 것이다.
        //   blob 은 빈 배열로 싣기로 해 놓고 그 짝인 파일명만 NOT NULL 로 막히면,
        //   자료가 없는 행은 <통째로> 사라진다 — 없는 것을 없는 대로 싣자는 정책과 어긋난다.
        if (value is null or DBNull && !tc.IsNullable && !tc.HasDefault
            && _snips is { } fp && fp.Handles(table, name)
            && fp.Resolve(plan, tc, row, out var filled))
        {
            value = filled;
        }
        return value;
    }

    /// <summary>소스에 대응 컬럼이 없는 타겟 전용 컬럼: 관례값 → 세대 기본값 → 파일 제공자 → 생략/스킵.</summary>
    private bool ResolveTargetOnly(
        TablePlan plan, TargetColumn tc, IReadOnlyDictionary<string, object?> row, out object? value)
    {
        value = null;
        var name = tc.Name;

        // 6) 타겟 전용 관례값
        //   [찾기:세대] 상수를 박지 않는다 — DELETED 는 세대마다 '정상' 값이 다르다
        //   (구세대 0 · 신세대 1). 여기는 <소스에 동명 컬럼이 없을 때>만 닿는 길이고,
        //   소스에 값이 있으면 위쪽 매핑 경로가 TransformMapped 로 값맵을 적용한다.
        //   상수 0 으로 덮으면 신세대에서 CHECK 위반이거나, 더 나쁘게는 삭제 행이 되살아난다.
        switch (name.ToUpperInvariant())
        {
            case "CHNG_DATETIME": value = DateTime.Now; return true;
            case "ROWGUID":       return false;               // DB 기본값 newid()
        }
        if (_profile.Default(name) is int genDefault)
        {
            value = genDefault;
            return true;
        }

        // [NAIMS-ISSUE:FLAG-FILE] 6.5) 파일에서 오는 blob 은 규칙표 등재 여부와 무관하게 제공자가 맡는다.
        //   국기(STD_COUNTRY_CODES.FLAG_FILE)는 COLUMN_RULES 에 항목이 없고 nullable 이라,
        //   바로 아래 "nullable → 생략" 에 걸려 INSERT 목록에서 통째로 빠져 있었다.
        //   오류도 경고도 없이 전부 NULL 이 됐다 — 실측 2026-08-19: 8행 전부 NULL,
        //   CTRYIMAGE 에는 KR/US/JP/RU/KP/SC/Antigua 7개 파일이 멀쩡히 있었는데도.
        //
        //   어느 컬럼이 파일에서 오는지는 제공자가 Handles 로 이미 알고 있다. 그 지식을
        //   규칙표 등재 여부에 종속시키면, 표에 한 줄 빠뜨리는 것만으로 자료가 <b>조용히</b>
        //   사라진다. 규칙표는 '변환 방법'을 적는 곳이지 '이 컬럼이 존재하는가'를 정하는 곳이 아니다.
        if (_snips is { } fileProvider && fileProvider.Handles(plan.TargetTable, name))
            return fileProvider.Resolve(plan, tc, row, out value);

        // 7) NOT NULL 인데 규칙이 없으면 행 스킵 대상
        if (!tc.IsNullable && !tc.HasDefault)
            throw new RowSkip($"{name} 값 결정 규칙 없음 (NOT NULL)", SkipKind.NoRule);
        return false;   // nullable/기본값 → 생략
    }

    /// <summary>COLUMN_RULES 한 건을 값으로 해석.</summary>
    private bool ResolveColumnRule(
        TablePlan plan, TargetColumn tc, RuleColumn cr,
        IReadOnlyDictionary<string, string> tgtToSrc,
        IReadOnlyDictionary<string, object?> row, long srcPk, out object? value)
    {
        var name = tc.Name;
        var rule = cr.Rule;

        // 고정/산출 값
        if (TryFixedRuleValue(name, tgtToSrc, row, out value)) return true;

        // [NAIMS-ISSUE:RULE-IS-COLUMN] 규칙 문구가 곧 소스 컬럼명인 경우가 있다
        //   (예: STD_REFERENCE_DATA.FILE_NAME 의 rule = "IMG_FILENAME").
        //   이름이 달라 ColumnMapper 가 못 잇고, 단위 변환도 아니라 어느 분기에도 안 걸려
        //   "규칙미구현" 으로 행이 통째로 스킵됐다(실측 IMAGE_DATA 3건 전량).
        //   규칙 문구가 이 소스 행에 실제로 있는 컬럼명과 정확히 같으면 그 값을 그대로 쓴다.
        if (row.ContainsKey(rule))
        {
            var raw = _crypto.ResolveValue(plan.SourceTable, rule, row.GetValueOrDefault(rule), srcPk);
            value = TransformMapped(plan, name, raw, tc);
            return true;
        }

        if (TryConvertUnit(plan, name, rule, tgtToSrc, row, out value)) return true;

        // 스니펫 blob·산출 컬럼은 파일 제공자에 위임
        if (_snips != null && _snips.Handles(plan.TargetTable, name))
            return _snips.Resolve(plan, tc, row, out value);

        // 나머지(미결 등): nullable 이면 생략, 아니면 행 스킵
        if (tc.IsNullable || tc.HasDefault) return false;
        throw new RowSkip($"{name} 규칙 '{rule}' 미구현 (verdict={cr.Verdict})", SkipKind.RuleNotImplemented);
    }

    /// <summary>규칙 컬럼 중 값이 고정이거나 다른 테이블에서 산출되는 것. 해당 없으면 false.</summary>
    private bool TryFixedRuleValue(
        string name, IReadOnlyDictionary<string, string> tgtToSrc,
        IReadOnlyDictionary<string, object?> row, out object? value)
    {
        value = null;
        switch (name.ToUpperInvariant())
        {
            case "REF_TARGET_TYPE":
                value = MigrationRules.RefTargetType("VESSEL"); return true;   // 함정=5
            case "FILE_TYPE":
                value = 1; return true;                                        // 이미지(png)
            case "INTEGRAL_TIME":
                value = -1f; return true;
            case "GRAM_UPDATE_TIME":
                value = (float)DateTimeOffset.Now.ToUnixTimeSeconds(); return true;
            case "SOURCE":
                // 소스 SOURCE 를 그대로 (동일명칭)
                if (tgtToSrc.TryGetValue(name, out var sc0))
                { value = row.GetValueOrDefault(sc0) ?? DBNull.Value; return true; }
                value = DBNull.Value; return true;
            case "REF_TARGET_ID":
                // IMAGE_DATA: 소스 VESSEL_ID → VESSEL_DATA 신규 RECORD_ID
                var vid = _ids.Translate("VESSEL_DATA", row.GetValueOrDefault("VESSEL_ID"));
                if (vid == null) throw new RowSkip("REF_TARGET_ID: VESSEL_DATA 부모 미이관", SkipKind.FkParentMissing);
                value = vid.Value; return true;
            default:
                return false;
        }
    }

    // ── 단위 변환 ─────────────────────────────────────────────────
    // [NAIMS-ISSUE:UNIT-CONV] 판정 순서 주의: "×1000000" 은 "×1000" 을 포함하므로
    // 반드시 긴 패턴(µs)을 먼저 본다. 예전에는 규칙 문구 순서에 따라 계수가 뒤바뀔 수 있었다.
    // 또한 소스가 NULL 이면 0 이 아니라 NULL 을 보존한다(0초와 "값 없음"은 다르다).
    /// <summary>규칙 문구가 단위 변환(초→µs · 초→ms · km→해리)이면 변환 값을 낸다. 아니면 false.</summary>
    private bool TryConvertUnit(
        TablePlan plan, string name, string rule, IReadOnlyDictionary<string, string> tgtToSrc,
        IReadOnlyDictionary<string, object?> row, out object? value)
    {
        // 초 → µs (AI/TR: A_START_MICROSEC)
        if (rule.Contains("×1000000") || rule.Contains("µs"))
        {
            value = TimeOfDayValue(plan, name, tgtToSrc, row, 1_000_000L, UsPerDay, "µs");
            return true;
        }

        // 초 → ms (NB: A_START_MILLISEC — 타겟 컬럼이 밀리초. AAS: NB DB a_start_time 도 초)
        if (rule.Contains("×1000") || rule.Contains("ms)") || rule.Contains("밀리"))
        {
            value = TimeOfDayValue(plan, name, tgtToSrc, row, 1_000L, MsPerDay, "ms");
            return true;
        }

        // km → 해리(NM): DISTANCE_KM → DET_DISTANCE_NM. 1 NM = 1.852 km.
        // 규칙 노트에만 있고 구현이 없어 km 값이 NM 컬럼에 무변환 적재되던 것을 바로잡는다.
        if (rule.Contains("÷1.852") || rule.Contains("/1.852") || rule.Contains("NM"))
        {
            var srcCol = tgtToSrc.GetValueOrDefault(name) ?? "DISTANCE_KM";
            var raw = row.GetValueOrDefault(srcCol);
            value = IsNull(raw) ? DBNull.Value : Convert.ToDouble(raw) / 1.852;
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>자정 이후 초를 <paramref name="factor"/> 배 단위로 바꾸고 하루 범위를 점검한다. NULL 은 보존.</summary>
    private object TimeOfDayValue(
        TablePlan plan, string name, IReadOnlyDictionary<string, string> tgtToSrc,
        IReadOnlyDictionary<string, object?> row, long factor, long perDay, string unit)
    {
        var srcCol = tgtToSrc.GetValueOrDefault(name)
                     ?? (name.Contains("START") ? "A_START_TIME" : "A_END_TIME");
        var raw = row.GetValueOrDefault(srcCol);
        object value = IsNull(raw) ? DBNull.Value : NormalizeTimeOfDay(plan, name, ToLong(raw)) * factor;
        CheckTimeOfDay(plan, name, value, perDay, unit);
        return value;
    }

    /// <summary>일반 매핑 값 변환: DELETED 형변환, COMMENT 말머리, 타입 캐스팅.</summary>
    private object? TransformMapped(TablePlan plan, string tgtCol, object? raw, TargetColumn tc)
    {
        if (raw == null || raw is DBNull)
            return DBNull.Value;

        // COMMENT 계열 말머리
        if (MigrationRules.IsCommentColumn(tgtCol))
            return MigrationRules.ApplyCommentPrefix(Convert.ToString(raw)) ?? (object)DBNull.Value;

        // [찾기:세대] 261103 묶음 값 변환(거리 ×1000 · ENUM 1-based · DELETED 0/1→1/2).
        //   <b>이 호출은 한 곳뿐이어야 한다</b> — Transform 은 멱등이 아니라서 두 번 걸면
        //   plus1 이 +2 가 된다. 여기서만 부르고, TargetProfileTests 가 그 단일성을 지킨다.
        raw = _profile.Transform(plan.TargetTable, tgtCol, raw, onForbidden: msg =>
        {
            if (CurrentResult != null) CurrentResult.TimeOfDayRangeWarnings++;
            if (_valueXformWarned.Add($"{plan.TargetTable}.{tgtCol}")) _log("    ! " + msg);
        });
        if (raw == null || raw is DBNull) return DBNull.Value;

        return ConvertScalar(raw, tc);
    }
}
