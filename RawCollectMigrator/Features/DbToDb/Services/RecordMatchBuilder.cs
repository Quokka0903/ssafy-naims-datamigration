using System.Data;
using System.Globalization;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

// [찾기:레코드매칭]
/// <summary>
/// 레코드 단위 소스↔타겟 매칭표를 만든다.
///
/// 왜 "정렬해서 맞춰보기"가 아니라 이 방식인가 —
///   이관기는 행을 넣을 때마다 (소스 PK → 타겟 RECORD_ID) 짝을 <see cref="IdRemapper"/> 에 적어 둔다.
///   그래서 <b>추정할 필요가 없다</b>. 키를 정렬해 맞추는 방식은 값이 같은 행이 여럿이거나
///   (레거시에 흔하다) 정렬 기준이 NULL 이면 조용히 어긋나는데, 여기서는 그럴 여지가 없다.
///   정렬은 "짝을 찾는 수단"이 아니라 "이미 확정된 짝을 사람이 보기 좋게 늘어놓는 수단"이다.
///
/// 그래서 이 표가 검증하는 것은 "누가 누구로 갔나"(짝)가 아니라 <b>"가서 값이 보존됐나"</b> 다:
///   · 핵심 필드(테이블의 dedup 키 = 그 행을 식별하는 값)가 좌우 같은가
///   · FK 가 부모의 신규 RECORD_ID 로 제대로 치환됐는가
///
/// 짝이 기록되지 않은 행(부모단위 스킵·링크 재사용)은 애초에 여기 나오지 않는다 — 없는 것을
/// 있는 것처럼 보이지 않게 하려는 것이며, 건수는 요약에 그대로 드러낸다.
/// </summary>
public static partial class RecordMatchBuilder
{
    /// <summary>판정값 — DataGrid 행 색상 트리거와 필터에 함께 쓴다.</summary>
    public const string VerdictOk = "일치";
    public const string VerdictBad = "불일치";
    public const string VerdictUnknown = "확인불가";

    public const string ColVerdict = "판정";
    public const string ColKind = "구분";

    // [찾기:불일치셀]
    /// <summary>
    /// 그 행에서 <b>어긋난 셀이 어느 열인지</b> 적어 두는 숨은 컬럼.
    /// 값은 <c>|열이름|열이름|</c> 꼴이라 <c>|헤더|</c> 로 그냥 찾으면 된다.
    ///
    /// 왜 표 안에 넣나 — 화면(셀 색)과 판정(차이 계산)이 <b>같은 한 번의 비교</b>에서 나와야
    /// 한다. 화면이 따로 다시 비교하면 규칙이 갈라져(공백패딩·부동소수 오차 등) "빨간데 차이는
    /// 비어 있음" 같은 모순이 생기고, 그 순간 사람은 색을 믿지 않게 된다.
    /// TSV 로 내보낼 때는 빼고 저장한다 — 사람이 읽을 열이 아니다.
    /// </summary>
    public const string ColDiffCells = "__불일치셀";

    // [찾기:레코드매칭] [NAIMS-ISSUE:UNREADABLE-NOT-MISMATCH]
    /// <summary>
    /// 소스에서 <b>읽지 못한</b> 컬럼을 골라낸다.
    ///
    /// 왜 따로 다루나 — 암호화 컬럼(VESSEL_NAME 등)은 복호화 컨텍스트가 없으면 조회에서
    /// 통째로 빠진다(암호문을 그대로 내보이지 않으려는 설계다). 그러면 소스 값이 빈 칸이 되고,
    /// 그대로 비교하면 <b>모든 행이 "값이 다르다"</b> 로 찍힌다 — 실측 2026-08-19:
    /// VESSEL_DATA 19건 전량이 그렇게 불일치로 나왔다. 실제로는 이관이 멀쩡했고,
    /// 대조하는 쪽이 값을 못 읽었을 뿐이다.
    ///
    /// <b>못 읽은 것과 다른 것은 다르다.</b> 섞어 세면 도구가 거짓 경보를 내고,
    /// 거짓 경보를 몇 번 보면 사람은 진짜 경보도 넘기게 된다.
    /// 그래서 읽히지 않은 컬럼은 비교에서 빼고, 뺐다는 사실을 요약에 적는다.
    /// </summary>
    private static List<string> Unreadable(
        DataTable srcDt, IEnumerable<string> targetCols, Dictionary<string, string> tgtToSrc) =>
        targetCols.Where(k => tgtToSrc.TryGetValue(k, out var sc) && !srcDt.Columns.Contains(sc))
                  .ToList();

    /// <summary>왜 못 읽었는지 사람이 조치할 수 있게 적는다.</summary>
    private static string UnreadableNote(
        IReadOnlyList<string> cols, Dictionary<string, string> tgtToSrc,
        DbProviderKind kind, string srcTable, bool hasCrypto)
    {
        if (cols.Count == 0) return "";
        bool enc = cols.Any(k => tgtToSrc.TryGetValue(k, out var sc)
                                 && CryptoContext.IsEncrypted(kind, srcTable, sc));
        string names = string.Join(", ", cols.Take(4));
        if (cols.Count > 4) names += $" 외 {cols.Count - 4}";
        return enc && !hasCrypto
            ? $"   ⚠ 암호화 컬럼({names})은 복호화 컨텍스트가 없어 <대조에서 제외>했습니다 — " +
              "작업 화면의 [복호화 불러오기] 를 켜고 다시 대조하세요. 불일치가 아닙니다."
            : $"   ⚠ 소스에서 읽지 못한 컬럼({names})은 대조에서 제외했습니다 — 불일치가 아닙니다.";
    }

    /// <summary>어긋난 열 목록을 <see cref="ColDiffCells"/> 표기로 만든다.</summary>
    private static string Mark(IReadOnlyCollection<string> cols) =>
        cols.Count == 0 ? "" : "|" + string.Join("|", cols) + "|";

    public sealed class Result
    {
        public DataTable Table { get; init; } = new();
        public string Summary { get; init; } = "";
        public int Matched { get; init; }
        public int Mismatched { get; init; }
        public int Unknown { get; init; }
        /// <summary>비교에 실제로 쓴 핵심 필드(타겟 컬럼명).</summary>
        public IReadOnlyList<string> KeyColumns { get; init; } = Array.Empty<string>();
    }

    /// <summary>
    /// 한 테이블의 레코드 매칭표를 만든다(소스·타겟 DB 읽기 전용).
    /// </summary>
    /// <param name="r">이관 결과(짝 목록 IdPairs 포함).</param>
    /// <param name="plan">그 테이블의 이관 계획 — 핵심 필드(dedup 키)와 FK 정의를 여기서 얻는다.</param>
    /// <param name="opt">접속 정보 재사용용 실행 옵션.</param>
    /// <param name="translate">
    /// (부모 소스테이블, 소스 PK) → 타겟 RECORD_ID. FK 치환이 맞는지 대조하는 데 쓴다.
    /// 이번 실행의 전체 리포트에서 만들어 넘긴다.
    /// </param>
    /// <param name="crypto">소스 이름컬럼 복호화 컨텍스트(없으면 암호화 컬럼은 비교에서 빠진다).</param>
    /// <param name="limit">표시 상한(대용량 테이블 보호).</param>
    public static async Task<Result> BuildAsync(
        TableResult r, TablePlan? plan, DbToDbOptions opt,
        Func<string, long, long?> translate, CryptoContext? crypto,
        int limit, CancellationToken ct = default)
    {
        var pairs = r.IdPairs.Take(limit).ToList();
        if (pairs.Count == 0 || string.IsNullOrEmpty(r.SourcePk))
        {
            return new Result
            {
                Summary = "이번 실행에서 (소스 PK → 타겟 RECORD_ID) 짝이 기록된 행이 없습니다. " +
                          "부모단위 스킵·링크 재사용 행은 타겟 RECORD_ID 를 몰라 짝을 남기지 않습니다.",
            };
        }

        var m = await LoadMatchContextAsync(r, opt, ct);
        if (m == null)
            return new Result { Summary = "소스 또는 타겟 스키마를 읽지 못해 매칭표를 만들 수 없습니다." };

        // [찾기:레코드매칭] 대조 컬럼은 <핵심 필드만> 이 아니라 대응이 확정된 것 전부다.
        //   예전에는 dedup 키 3개까지만 봤다. 그러면 "키는 맞는데 안의 값이 달라진 행" 을
        //   영영 못 잡는다 — 이관 검증에서 정작 찾아야 하는 것이 그건데.
        //   'DB 간 데이터 비교' 와 같은 규칙(PickCompareColumns)을 쓴다: 두 방식이 서로 다른 범위를
        //   보면, 한쪽에서 통과한 행이 다른 쪽에서 걸리는 이유를 설명할 수 없게 된다.
        var keyCols = PickKeyColumns(plan, m.Maps, m.TgtToSrc, m.SrcHas, m.TgtHas);
        var cmpCols = PickCompareColumns(
            m.Maps, m.TgtToSrc, m.SrcHas, m.TgtHas, keyCols, m.SrcCols, m.TgtCols, r.SourcePk,
            opt.SourceKind, r.Source, crypto != null);

        var fks = (plan?.ForeignKeys ?? Array.Empty<ForeignKeyLink>())
            .Where(f => m.SrcHas.Contains(f.SourceColumn) && m.TgtHas.Contains(f.TargetColumn))
            .ToList();

        // ── 양쪽에서 필요한 컬럼만 읽는다 ──
        var srcNeed = new List<string> { r.SourcePk };
        srcNeed.AddRange(fks.Select(f => f.SourceColumn));
        srcNeed.AddRange(cmpCols.Select(k => m.TgtToSrc[k]));

        var tgtNeed = new List<string> { "RECORD_ID" };
        tgtNeed.AddRange(fks.Select(f => f.TargetColumn));
        tgtNeed.AddRange(cmpCols);

        var srcDt = await TableInspector.GetRowsByIdsAsync(
            opt.SourceKind, opt.SourceMode, opt.SourceConnStr, r.Source,
            Pick(m.SrcCols, srcNeed), r.SourcePk, pairs.Select(p => p.Src).ToList(), crypto, ct);
        var tgtDt = await TableInspector.GetRowsByIdsAsync(
            DbProviderKind.MsSql, DbConnectionMode.Direct, opt.TargetConnStr, r.Target,
            Pick(m.TgtCols, tgtNeed), "RECORD_ID", pairs.Select(p => p.Tgt).ToList(), null, ct);

        var srcById = IndexBy(srcDt, r.SourcePk);
        var tgtById = IndexBy(tgtDt, "RECORD_ID");

        // [NAIMS-ISSUE:UNREADABLE-NOT-MISMATCH] 소스에서 못 읽은 컬럼은 비교하지 않는다.
        var unread = Unreadable(srcDt, cmpCols, m.TgtToSrc);
        if (unread.Count > 0)
            cmpCols = cmpCols.Where(k => !unread.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList();
        string unreadNote = UnreadableNote(unread, m.TgtToSrc, opt.SourceKind, r.Source, crypto != null);

        var dt = NewPairTable(r.SourcePk, fks, cmpCols, m.TgtToSrc);

        int ok = 0, bad = 0, unk = 0;
        foreach (var (src, tgt) in pairs)
        {
            ct.ThrowIfCancellationRequested();
            var row = dt.NewRow();
            row[ColKind] = r.ReusedSourcePks.Contains(src) ? "재사용" : "신규";
            row[$"소스 {r.SourcePk}"] = src;
            row["타겟 RECORD_ID"] = tgt;

            srcById.TryGetValue(src, out var sRow);
            tgtById.TryGetValue(tgt, out var tRow);
            var (diffs, badCells, unknown) = ComparePair(row, sRow, tRow, fks, cmpCols, m, translate, r.Target);

            string verdict = unknown ? VerdictUnknown : diffs.Count == 0 ? VerdictOk : VerdictBad;
            if (verdict == VerdictOk) ok++;
            else if (verdict == VerdictBad) bad++;
            else unk++;

            row[ColVerdict] = verdict;
            row["차이"] = string.Join(" | ", diffs);
            row[ColDiffCells] = Mark(badCells);
            dt.Rows.Add(row);
        }

        return new Result
        {
            Table = dt,
            Matched = ok,
            Mismatched = bad,
            Unknown = unk,
            KeyColumns = cmpCols,
            Summary = $"일치 {ok:N0} · 불일치 {bad:N0} · 확인불가 {unk:N0}   |   " +
                      PairScopeNote(cmpCols.Count, r.IdPairs.Count, pairs.Count, limit) + unreadNote,
        };
    }

    /// <summary>요약 뒷부분: 대조 컬럼 수(상한 표시)와 표시한 짝 수.</summary>
    private static string PairScopeNote(int cmpCount, int pairTotal, int pairShown, int limit)
    {
        string keyText = cmpCount > 0
            ? $"대조 컬럼 {cmpCount:N0}개" + (cmpCount >= CompareColumnCap ? $"(상한 {CompareColumnCap})" : "")
            : "⚠ 대조할 컬럼을 찾지 못했습니다 — PK·FK 만 대조했습니다";
        string more = pairTotal > pairShown
            ? $"   |   짝 {pairTotal:N0}건 중 {pairShown:N0}건 표시(상한 {limit:N0})"
            : "";
        return keyText + more;
    }

    /// <summary>양쪽 스키마 · 컬럼 대응 · 타겟 세대. 실행기와 같은 대응 · 같은 세대 규약으로 비교하기 위함.</summary>
    private sealed record MatchContext(
        List<ColumnInfo> SrcCols, List<ColumnInfo> TgtCols, List<ColumnMapping> Maps,
        Dictionary<string, string> TgtToSrc, HashSet<string> SrcHas, HashSet<string> TgtHas,
        TargetProfile Profile);

    /// <summary>비교 준비. 소스나 타겟 스키마를 못 읽으면 null.</summary>
    private static async Task<MatchContext?> LoadMatchContextAsync(TableResult r, DbToDbOptions opt, CancellationToken ct)
    {
        var srcCols = await TableInspector.GetColumnsAsync(
            opt.SourceKind, opt.SourceMode, opt.SourceConnStr, r.Source, ct);
        var tgtCols = await TableInspector.GetColumnsAsync(
            DbProviderKind.MsSql, DbConnectionMode.Direct, opt.TargetConnStr, r.Target, ct);
        if (srcCols.Count == 0 || tgtCols.Count == 0) return null;

        var maps = ColumnMapper.Build(srcCols, tgtCols, r.Source, r.Target);
        // [찾기:세대] 비교도 실행기와 같은 세대 규약을 써야 한다. 다르면 표가 거짓말을 한다.
        var profile = await TargetProfile.ProbeAsync(opt.TargetConnStr, null, ct);

        // 타겟 컬럼명 → 소스 컬럼명 (실제 INSERT 에 쓰인 것과 같은 대응)
        var tgtToSrc = maps
            .Where(m => m.Status is MappingStatus.Exact or MappingStatus.Renamed)
            .Where(m => m.SourceName.Length > 0 && m.TargetName.Length > 0)
            .GroupBy(m => m.TargetName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().SourceName, StringComparer.OrdinalIgnoreCase);

        var srcHas = srcCols.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tgtHas = tgtCols.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new MatchContext(srcCols, tgtCols, maps, tgtToSrc, srcHas, tgtHas, profile);
    }

    /// <summary>'이번 실행 기록' 매칭표의 빈 틀.</summary>
    private static DataTable NewPairTable(
        string sourcePk, List<ForeignKeyLink> fks, List<string> cmpCols, Dictionary<string, string> tgtToSrc)
    {
        var dt = new DataTable();
        dt.Columns.Add(ColVerdict, typeof(string));
        dt.Columns.Add(ColKind, typeof(string));
        dt.Columns.Add($"소스 {sourcePk}", typeof(long));
        dt.Columns.Add("타겟 RECORD_ID", typeof(long));
        foreach (var f in fks)
        {
            dt.Columns.Add($"FK {f.SourceColumn}(소스)", typeof(string));
            dt.Columns.Add($"FK {f.TargetColumn}(타겟)", typeof(string));
        }
        foreach (var k in cmpCols)
        {
            dt.Columns.Add($"{tgtToSrc[k]}(소스)", typeof(string));
            dt.Columns.Add($"{k}(타겟)", typeof(string));
        }
        dt.Columns.Add("차이", typeof(string));
        dt.Columns.Add(ColDiffCells, typeof(string));   // [찾기:불일치셀] 화면용 숨은 표시
        return dt;
    }

    /// <summary>짝지어진 두 행의 FK 치환과 값을 대조해 칸을 채운다. 한쪽 행이 없거나 FK 를 해석 못 하면 확인불가.</summary>
    private static (List<string> Diffs, List<string> BadCells, bool Unknown) ComparePair(
        DataRow row, DataRow? sRow, DataRow? tRow, List<ForeignKeyLink> fks, List<string> cmpCols,
        MatchContext m, Func<string, long, long?> translate, string targetTable)
    {
        var diffs = new List<string>();
        var badCells = new List<string>();
        bool unknown = sRow == null || tRow == null;
        if (sRow == null) diffs.Add("소스 행 없음(삭제됨?)");
        if (tRow == null) diffs.Add("타겟 행 없음");

        foreach (var f in fks)
            unknown = CompareForeignKey(row, sRow, tRow, f, translate, unknown, diffs, badCells);

        foreach (var k in cmpCols)
        {
            var sv = Val(sRow, m.TgtToSrc[k]);
            var tv = Val(tRow, k);
            row[$"{m.TgtToSrc[k]}(소스)"] = Show(sv);
            row[$"{k}(타겟)"] = Show(tv);
            if (unknown) continue;
            if (!MeansSame(sv, tv, m.TgtToSrc[k], k, targetTable, m.Profile))
            {
                diffs.Add($"{k}: '{Show(sv)}' → '{Show(tv)}'");
                badCells.Add($"{m.TgtToSrc[k]}(소스)");
                badCells.Add($"{k}(타겟)");
            }
        }
        return (diffs, badCells, unknown);
    }

    /// <summary>
    /// FK 한 개 대조. FK 는 값이 같아야 하는 게 아니라 "부모의 신규 RECORD_ID 로 바뀌어야" 맞다.
    /// </summary>
    /// <returns>대조 뒤의 확인불가 여부.</returns>
    private static bool CompareForeignKey(
        DataRow row, DataRow? sRow, DataRow? tRow, ForeignKeyLink f, Func<string, long, long?> translate,
        bool unknown, List<string> diffs, List<string> badCells)
    {
        var sv = Val(sRow, f.SourceColumn);
        var tv = Val(tRow, f.TargetColumn);
        row[$"FK {f.SourceColumn}(소스)"] = Show(sv);
        row[$"FK {f.TargetColumn}(타겟)"] = Show(tv);
        if (unknown) return true;

        // [NAIMS-ISSUE:FK-ZERO-IS-NONE] 레거시 FK 0 은 <참조 없음> 이다(PULSES.*_SEG_ID 등).
        //   부모 짝이 없는 게 당연하므로 '확인불가' 로 둘 일이 아니다 — 확인불가가 쌓이면
        //   정말 확인해야 할 행이 그 속에 묻힌다. 타겟도 비었으면 그게 정답이다.
        if (IsNone(sv))
        {
            if (!IsNone(tv) && !f.Optional)
                diffs.Add($"{f.TargetColumn}: 소스 FK 가 '참조 없음'(0/NULL)인데 타겟에 값 있음");
            return false;
        }
        if (!TryLong(sv, out var sFk)) { diffs.Add($"{f.SourceColumn}: FK 값 해석 불가"); return true; }
        var expect = translate(f.ParentSourceTable, sFk);
        if (expect == null) { diffs.Add($"{f.TargetColumn}: 부모 짝 기록 없음 — 대조 불가"); return true; }
        if (!TryLong(tv, out var tFk) || tFk != expect.Value)
        {
            diffs.Add($"{f.TargetColumn}: 기대 {expect.Value} ≠ 실제 {Show(tv)}");
            badCells.Add($"FK {f.SourceColumn}(소스)");
            badCells.Add($"FK {f.TargetColumn}(타겟)");
        }
        return false;
    }

    private static object? Val(DataRow? row, string col) =>
        row != null && row.Table.Columns.Contains(col) ? row[col] : null;

    private static string Show(object? v) =>
        v is null or DBNull ? "" : (Convert.ToString(v, CultureInfo.InvariantCulture) ?? "").Trim();

    /// <summary>요청 컬럼 중 실제로 존재하는 것만, 중복 없이 골라낸다.</summary>
    private static List<ColumnInfo> Pick(IReadOnlyList<ColumnInfo> all, IEnumerable<string> want)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var outp = new List<ColumnInfo>();
        foreach (var w in want)
        {
            if (!seen.Add(w)) continue;
            var c = all.FirstOrDefault(x => x.Name.Equals(w, StringComparison.OrdinalIgnoreCase));
            if (c != null) outp.Add(c);
        }
        return outp;
    }

    /// <summary>조회 결과를 ID 로 색인한다(행 순서는 DB 가 보장하지 않으므로 인덱스로 맞추지 않는다).</summary>
    private static Dictionary<long, DataRow> IndexBy(DataTable dt, string idColumn)
    {
        var map = new Dictionary<long, DataRow>();
        if (!dt.Columns.Contains(idColumn)) return map;
        foreach (DataRow row in dt.Rows)
            if (TryLong(row[idColumn], out var id)) map[id] = row;
        return map;
    }
}
