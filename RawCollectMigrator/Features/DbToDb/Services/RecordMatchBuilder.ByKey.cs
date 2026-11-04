using System.Data;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

// "DB 간 데이터 비교" 모드: 자연키로 소스 ↔ 타겟 행을 맞춘다.
public static partial class RecordMatchBuilder
{

    public const string VerdictSrcOnly = "소스에만";

    public const string VerdictTgtOnly = "타겟에만";

    public const string VerdictAmbiguous = "키중복";

    // [찾기:레코드매칭]
    /// <summary>
    /// "DB 간 데이터 비교" 모드 — 이관 세션 기록 없이 <b>자연키(파일명 등)만으로</b>
    /// 소스↔타겟 레코드를 맞춘다.
    ///
    /// 언제 쓰나 — 예전에 이관해 둔 DB 를 나중에 검증할 때. 그때는 (소스 PK → 타겟 RECORD_ID)
    /// 짝이 남아 있지 않으므로 값으로 맞추는 수밖에 없다.
    ///
    /// 왜 "정렬해서 나란히 놓기"가 아니라 키 사전인가 —
    ///   좌우를 각각 정렬해 같은 인덱스끼리 짝지으면, 한쪽에 스킵된 행이 하나만 있어도
    ///   그 아래가 전부 한 칸씩 밀린 채 "전부 불일치"로 보인다(실측: TR_SNIPPET 4건 전량 스킵).
    ///   키로 사전을 만들면 빠진 행은 "소스에만" 한 줄로 정확히 드러나고 나머지는 멀쩡히 맞는다.
    ///   정렬은 사람이 보기 위한 것이지 짝을 찾는 수단이 아니다.
    ///
    /// 한계는 숨기지 않는다 — 같은 키가 여러 행에 있으면 그 행들은 <see cref="VerdictAmbiguous"/>
    /// 로 남기고 짝짓지 않는다. 레거시 파일명은 실제로 여러 행이 공유하는 경우가 있다.
    /// </summary>
    public static async Task<Result> BuildByKeyAsync(
        TableResult r, TablePlan? plan, DbToDbOptions opt,
        CryptoContext? crypto, int limit, CancellationToken ct = default)
    {
        var m = await LoadMatchContextAsync(r, opt, ct);
        if (m == null) return new Result { Summary = "소스 또는 타겟 스키마를 읽지 못했습니다." };

        var keyCols = PickKeyColumns(plan, m.Maps, m.TgtToSrc, m.SrcHas, m.TgtHas);
        if (keyCols.Count == 0)
            return new Result
            {
                Summary = "이 테이블에는 좌우를 맞출 자연키(파일명·명칭 등)가 없습니다. " +
                          "'이번 실행 기록' 방식으로 보세요.",
            };

        // [찾기:불일치셀] 자연키로 짝을 찾은 뒤, 짝지어진 두 행의 <b>값이 실제로 같은가</b> 를 넓게 본다.
        //   키 컬럼만 비교하면 키로 맞춘 이상 언제나 같아서 불일치가 영영 나오지 않는다 —
        //   그건 검증이 아니라 자기 확인이다. 사후 검증에서 알고 싶은 것은 정확히
        //   "키는 맞는데 안의 값이 달라진 행" 이므로, 대응이 확정된 컬럼을 모두 대조한다.
        var cmpCols = PickCompareColumns(
            m.Maps, m.TgtToSrc, m.SrcHas, m.TgtHas, keyCols, m.SrcCols, m.TgtCols, r.SourcePk,
            opt.SourceKind, r.Source, crypto != null);
        bool capped = cmpCols.Count >= CompareColumnCap;

        var srcNeed = new List<string> { r.SourcePk };
        srcNeed.AddRange(cmpCols.Select(k => m.TgtToSrc[k]));
        var tgtNeed = new List<string> { "RECORD_ID" };
        tgtNeed.AddRange(cmpCols);

        var srcDt = await TableInspector.GetTopRowsAsync(
            opt.SourceKind, opt.SourceMode, opt.SourceConnStr, r.Source,
            Pick(m.SrcCols, srcNeed), limit, crypto, ct);
        var tgtDt = await TableInspector.GetTopRowsAsync(
            DbProviderKind.MsSql, DbConnectionMode.Direct, opt.TargetConnStr, r.Target,
            Pick(m.TgtCols, tgtNeed), limit, null, ct);

        // [NAIMS-ISSUE:UNREADABLE-NOT-MISMATCH]
        //   자연키를 못 읽으면 짝을 못 찾아 <전부 '소스에만'> 이 된다. 그건 대조 결과가 아니라
        //   대조를 못 했다는 뜻이므로, 결과처럼 보여 주지 않고 그 사실만 돌려준다.
        var unreadKey = Unreadable(srcDt, keyCols, m.TgtToSrc);
        if (unreadKey.Count > 0)
            return new Result
            {
                Summary = "자연키를 소스에서 읽지 못해 대조할 수 없습니다." +
                          UnreadableNote(unreadKey, m.TgtToSrc, opt.SourceKind, r.Source, crypto != null),
            };

        var unreadCmp = Unreadable(srcDt, cmpCols, m.TgtToSrc);
        if (unreadCmp.Count > 0)
            cmpCols = cmpCols.Where(k => !unreadCmp.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList();
        string unreadNote = UnreadableNote(unreadCmp, m.TgtToSrc, opt.SourceKind, r.Source, crypto != null);

        var (tgtByKey, tgtDup) = IndexTargetsByKey(tgtDt, keyCols);
        var dt = NewKeyTable(r.SourcePk, cmpCols, m.TgtToSrc);

        int ok = 0, bad = 0, unk = 0, onlyOne = 0;
        var usedTgt = new HashSet<string>(StringComparer.Ordinal);
        var srcKeyCols = keyCols.Select(k => m.TgtToSrc[k]).ToList();

        foreach (DataRow sRow in srcDt.Rows)
        {
            ct.ThrowIfCancellationRequested();
            var row = dt.NewRow();
            switch (MatchSourceRow(row, sRow, srcKeyCols, tgtByKey, tgtDup, usedTgt, cmpCols, m, r))
            {
                case KeyOutcome.Same: ok++; break;
                case KeyOutcome.Different: bad++; break;
                case KeyOutcome.Unknown: unk++; break;
                default: onlyOne++; break;
            }
            dt.Rows.Add(row);
        }

        onlyOne += AddTargetOnlyRows(dt, tgtByKey, usedTgt, cmpCols);

        return new Result
        {
            Table = dt,
            Matched = ok,
            Mismatched = bad + onlyOne,
            Unknown = unk,
            KeyColumns = keyCols,
            Summary = $"값까지 일치 {ok:N0} · 값 불일치 {bad:N0} · 한쪽에만 {onlyOne:N0} · 키중복/키없음 {unk:N0}" +
                      $"   |   자연키 {string.Join(" + ", keyCols)}" +
                      $"   |   대조 컬럼 {cmpCols.Count:N0}개" + (capped ? $"(상한 {CompareColumnCap})" : "") +
                      $"   |   각 {limit:N0}행 상한으로 읽었습니다" +
                      (tgtDup.Count > 0 ? $"   ⚠ 타겟에 중복 키 {tgtDup.Count}종" : "") + unreadNote,
        };
    }

    /// <summary>자연키 대조 한 줄의 판정 분류.</summary>
    private enum KeyOutcome { Same, Different, Unknown, OneSide }

    /// <summary>키 → 타겟 행. 같은 키가 둘 이상이면 짝짓지 않고 '키중복' 으로 남긴다.</summary>
    private static (Dictionary<string, DataRow> ByKey, HashSet<string> Duplicates) IndexTargetsByKey(
        DataTable tgtDt, IReadOnlyList<string> keyCols)
    {
        var tgtByKey = new Dictionary<string, DataRow>(StringComparer.Ordinal);
        var tgtDup = new HashSet<string>(StringComparer.Ordinal);
        foreach (DataRow row in tgtDt.Rows)
        {
            var k = KeyOf(row, keyCols);
            if (k.Length == 0) continue;
            if (!tgtByKey.TryAdd(k, row)) tgtDup.Add(k);
        }
        return (tgtByKey, tgtDup);
    }

    /// <summary>'DB 간 데이터 비교' 표의 빈 틀.</summary>
    private static DataTable NewKeyTable(string sourcePk, List<string> cmpCols, Dictionary<string, string> tgtToSrc)
    {
        var dt = new DataTable();
        dt.Columns.Add(ColVerdict, typeof(string));
        dt.Columns.Add("자연키", typeof(string));
        dt.Columns.Add($"소스 {sourcePk}", typeof(string));
        dt.Columns.Add("타겟 RECORD_ID", typeof(string));
        foreach (var k in cmpCols)
        {
            dt.Columns.Add($"{tgtToSrc[k]}(소스)", typeof(string));
            dt.Columns.Add($"{k}(타겟)", typeof(string));
        }
        dt.Columns.Add("차이", typeof(string));
        dt.Columns.Add(ColDiffCells, typeof(string));   // [찾기:불일치셀]
        return dt;
    }

    /// <summary>소스 행 하나를 자연키로 타겟에 맞추고 값을 대조해 표 한 줄을 채운다.</summary>
    private static KeyOutcome MatchSourceRow(
        DataRow row, DataRow sRow, List<string> srcKeyCols,
        Dictionary<string, DataRow> tgtByKey, HashSet<string> tgtDup, HashSet<string> usedTgt,
        List<string> cmpCols, MatchContext m, TableResult r)
    {
        var key = KeyOf(sRow, srcKeyCols);
        row["자연키"] = key;
        row[$"소스 {r.SourcePk}"] = Show(Val(sRow, r.SourcePk));
        foreach (var k in cmpCols)
            row[$"{m.TgtToSrc[k]}(소스)"] = Show(Val(sRow, m.TgtToSrc[k]));

        if (key.Length == 0 || tgtDup.Contains(key))
        {
            row[ColVerdict] = key.Length == 0 ? VerdictUnknown : VerdictAmbiguous;
            row["차이"] = key.Length == 0
                ? "자연키가 비어 있어 짝을 찾을 수 없습니다"
                : "타겟에 같은 자연키가 여럿이라 짝짓지 않았습니다";
            return KeyOutcome.Unknown;
        }
        if (!tgtByKey.TryGetValue(key, out var tRow))
        {
            row[ColVerdict] = VerdictSrcOnly;
            row["차이"] = "타겟에 같은 자연키의 행이 없습니다";
            return KeyOutcome.OneSide;
        }

        usedTgt.Add(key);
        row["타겟 RECORD_ID"] = Show(Val(tRow, "RECORD_ID"));

        var diffs = new List<string>();
        var badCells = new List<string>();
        foreach (var k in cmpCols)
        {
            var sv = Val(sRow, m.TgtToSrc[k]);
            var tv = Val(tRow, k);
            row[$"{k}(타겟)"] = Show(tv);
            if (MeansSame(sv, tv, m.TgtToSrc[k], k, r.Target, m.Profile)) continue;
            diffs.Add($"{k}: '{Show(sv)}' → '{Show(tv)}'");
            badCells.Add($"{m.TgtToSrc[k]}(소스)");
            badCells.Add($"{k}(타겟)");
        }
        row["차이"] = string.Join(" | ", diffs);
        row[ColDiffCells] = Mark(badCells);
        row[ColVerdict] = diffs.Count == 0 ? VerdictOk : VerdictBad;
        return diffs.Count == 0 ? KeyOutcome.Same : KeyOutcome.Different;
    }

    /// <summary>타겟에만 있는 행도 반드시 드러낸다 — 안 보이면 "과잉 적재"를 영영 모른다.</summary>
    /// <returns>더한 줄 수.</returns>
    private static int AddTargetOnlyRows(
        DataTable dt, Dictionary<string, DataRow> tgtByKey, HashSet<string> usedTgt, List<string> cmpCols)
    {
        int added = 0;
        foreach (var (k, tRow) in tgtByKey)
        {
            if (usedTgt.Contains(k)) continue;
            var row = dt.NewRow();
            row[ColVerdict] = VerdictTgtOnly;
            row["자연키"] = k;
            row["타겟 RECORD_ID"] = Show(Val(tRow, "RECORD_ID"));
            foreach (var kc in cmpCols) row[$"{kc}(타겟)"] = Show(Val(tRow, kc));
            row["차이"] = "소스에 같은 자연키의 행이 없습니다";
            dt.Rows.Add(row);
            added++;
        }
        return added;
    }

    /// <summary>여러 키 컬럼을 하나의 대조 문자열로 정규화한다(공백패딩·대소문자 무시).</summary>
    private static string KeyOf(DataRow row, IReadOnlyList<string> cols)
    {
        var parts = new List<string>(cols.Count);
        foreach (var c in cols)
        {
            var v = Val(row, c);
            if (v is null or DBNull) return "";        // 키가 비면 대조 불가 — 빈 키끼리 뭉치지 않게
            var t = Show(v);
            if (t.Length == 0) return "";
            parts.Add(t.ToUpperInvariant());
        }
        return string.Join("", parts);
    }
}
