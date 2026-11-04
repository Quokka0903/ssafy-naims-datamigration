using System.Data;
using System.Globalization;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

// 대조 컬럼 · 자연키 선택과 값 비교 규칙.
public static partial class RecordMatchBuilder
{

    /// <summary>사후 비교에서 한 번에 다룰 대조 컬럼 수 상한 — 표가 가로로 무한히 길어지면 읽힐 수 없다.</summary>
    private const int CompareColumnCap = 40;

    // [찾기:불일치셀]
    /// <summary>
    /// 사후 비교에서 <b>값을 대조할</b> 컬럼(타겟 이름)을 고른다. 자연키가 맨 앞에 온다.
    ///
    /// 일부러 뺀 것들 —
    ///   · RECORD_ID / 소스 PK : 신규 DB 가 새로 매기는 번호라 다른 것이 정상이다.
    ///   · REF_* (FK)          : 부모의 신규 번호로 치환되는 게 정상이라 값이 같으면 오히려 이상하다.
    ///                           (FK 치환이 맞는지는 '이번 실행 기록' 방식에서 따로 대조한다.)
    ///   · BLOB/RAW 등 대용량   : 표에 늘어놓을 수 없다. 그램·영상은 [미리보기] 로 눈으로 본다.
    ///     다만 암호화된 이름 컬럼(RAW)은 복호화되어 들어오므로, 복호 컨텍스트가 있을 때만 남긴다.
    /// </summary>
    private static List<string> PickCompareColumns(
        List<ColumnMapping> maps, Dictionary<string, string> tgtToSrc,
        IReadOnlySet<string> srcHas, IReadOnlySet<string> tgtHas,
        IReadOnlyList<string> keyCols,
        IReadOnlyList<ColumnInfo> srcCols, IReadOnlyList<ColumnInfo> tgtCols,
        string sourcePk, DbProviderKind srcKind, string srcTable, bool canDecrypt)
    {
        var srcType = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in srcCols) srcType[c.Name] = c.DataType;
        var tgtType = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in tgtCols) tgtType[c.Name] = c.DataType;

        var picked = new List<string>(keyCols);
        var seen = new HashSet<string>(keyCols, StringComparer.OrdinalIgnoreCase);

        foreach (var m in maps)
        {
            if (picked.Count >= CompareColumnCap) break;
            if (m.Status is not (MappingStatus.Exact or MappingStatus.Renamed)) continue;

            string t = m.TargetName, sc = m.SourceName;
            if (t.Length == 0 || sc.Length == 0) continue;
            if (!seen.Add(t)) continue;
            if (!IsMappedPair(t, sc, tgtToSrc, srcHas, tgtHas)) continue;
            if (IsRenumberedColumn(t, sc, sourcePk)) continue;

            bool bulky = IsBulky(srcType.GetValueOrDefault(sc, "")) || IsBulky(tgtType.GetValueOrDefault(t, ""));
            if (bulky && !(canDecrypt && CryptoContext.IsEncrypted(srcKind, srcTable, sc))) continue;

            picked.Add(t);
        }
        return picked;
    }

    /// <summary>양쪽에 실제로 있고, 실제 INSERT 에 쓴 대응과 같은 짝인가(별칭이 1:다 일 수 있다).</summary>
    private static bool IsMappedPair(
        string t, string sc, Dictionary<string, string> tgtToSrc, IReadOnlySet<string> srcHas, IReadOnlySet<string> tgtHas)
    {
        if (!tgtHas.Contains(t) || !srcHas.Contains(sc)) return false;
        return tgtToSrc.TryGetValue(t, out var mapped) && mapped.Equals(sc, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>이관이 새로 매기는 번호(RECORD_ID · 소스 PK · REF_* FK)라 값이 달라야 정상인 컬럼인가.</summary>
    private static bool IsRenumberedColumn(string targetCol, string sourceCol, string sourcePk) =>
        targetCol.Equals("RECORD_ID", StringComparison.OrdinalIgnoreCase)
        || sourceCol.Equals(sourcePk, StringComparison.OrdinalIgnoreCase)
        || targetCol.StartsWith("REF_", StringComparison.OrdinalIgnoreCase);

    /// <summary>표에 늘어놓을 수 없고 문자열로 비교해도 의미 없는 큰 자료형인가.</summary>
    private static bool IsBulky(string dataType)
    {
        var t = (dataType ?? "").ToUpperInvariant();
        return t.Contains("BLOB") || t.Contains("CLOB") || t.Contains("RAW")
            || t.Contains("BINARY") || t.Contains("IMAGE") || t.Contains("LONG")
            || t.Contains("TEXT") || t.Contains("XML");
    }

    /// <summary>
    /// 비교에 쓸 핵심 필드를 고른다. dedup 키가 곧 "그 행을 식별하는 값"이라 1순위다.
    /// 아무것도 없으면 이름·명칭류 텍스트 컬럼을 최대 3개까지 추정해 쓴다(없으면 빈 목록).
    /// </summary>
    private static List<string> PickKeyColumns(
        TablePlan? plan, List<ColumnMapping> maps, Dictionary<string, string> tgtToSrc,
        IReadOnlySet<string> srcHas, IReadOnlySet<string> tgtHas)
    {
        var picked = new List<string>();
        void TryAdd(string? c)
        {
            if (string.IsNullOrWhiteSpace(c)) return;
            if (picked.Contains(c, StringComparer.OrdinalIgnoreCase)) return;
            if (tgtHas.Contains(c) && tgtToSrc.TryGetValue(c, out var sc) && srcHas.Contains(sc)) picked.Add(c);
        }

        foreach (var k in plan?.DedupKeyColumns ?? Array.Empty<string>()) TryAdd(k);
        TryAdd(plan?.TargetKeyColumn);
        if (picked.Count > 0) return picked.Take(3).ToList();

        // 추정: 이름/명칭류를 우선하고, 없으면 대응이 확정된 비-FK 컬럼 앞에서부터.
        foreach (var m in maps.Where(m => m.Status is MappingStatus.Exact or MappingStatus.Renamed))
        {
            if (LooksLikeNaturalKey(m.TargetName)) TryAdd(m.TargetName);
            if (picked.Count >= 3) break;
        }
        return picked;
    }

    /// <summary>자연키로 추정할 만한 이름(NAME · CODE · _NO)인가. FK · RECORD_ID 는 아니다.</summary>
    private static bool LooksLikeNaturalKey(string t) =>
        !t.StartsWith("REF_", StringComparison.OrdinalIgnoreCase)
        && !t.Equals("RECORD_ID", StringComparison.OrdinalIgnoreCase)
        && (t.Contains("NAME", StringComparison.OrdinalIgnoreCase)
            || t.Contains("CODE", StringComparison.OrdinalIgnoreCase)
            || t.Contains("_NO", StringComparison.OrdinalIgnoreCase));

    // ── 값 비교 ──────────────────────────────────────────────────────
    // 레거시는 CHAR 고정폭 공백패딩·대소문자 혼용이 흔하다. 그것까지 "불일치"로 세면
    // 표가 온통 빨개져서 진짜 불일치가 묻힌다. 의미가 같으면 같은 것으로 본다.
    // 실수는 float(7자리) 왕복 오차가 있어 상대오차로 본다.

    // [찾기:의미비교] [NAIMS-ISSUE:COMPARE-SEMANTICS]
    /// <summary>
    /// 소스 값이 <b>이관 규칙을 거치면</b> 타겟 값이 되는지 본다.
    ///
    /// 원값끼리 맞대면 안 된다 — 이관은 값을 <b>일부러 바꾼다</b>. 바뀐 것을 "다르다" 고 세면
    /// 정상 이관이 전부 빨갛게 찍히고, 그 속에서 진짜 불일치는 보이지 않는다.
    /// 실측(2026-08-20): COMMENT 말머리와 시각 단위 환산 때문에 멀쩡한 행이 불일치로 나왔다.
    ///
    /// 반영하는 규칙(실행기와 같은 것):
    ///   · COMMENT 계열   : 말머리 <c>[NAIMS-I]</c> 를 붙여 넣는다 → 붙인 것과 비교
    ///   · 값 변환        : <see cref="TargetProfile.Transform"/> — 실행기가 쓰는 <b>그 규칙 그대로</b>
    ///                      (거리 km→m ×1,000 · ENUM 1-based · DELETED 0/1→1/2)
    ///   · 값 없음 센티넬 : 레거시 int.MaxValue 는 "없음" 이다 → 타겟 NULL 과 같은 뜻
    ///
    /// <para>
    /// [찾기:세대] 규칙을 여기 다시 적지 않는다 — 2026-11-04 에 실제로 어긋났다.
    /// 이 함수에는 <c>DISTANCE_KM → *_NM ÷1.852</c> 와 <c>A_START_TIME → *_MILLISEC ×1,000</c> 가
    /// 박혀 있었는데, 묶음 2·3 으로 <c>_NM</c> 열이 사라지고 시각 규칙도 근거를 잃었다.
    /// 그대로 두면 <b>정상 이관된 행이 전부 불일치로 찍혀</b> 검증의 눈이 멀어 버린다.
    /// 그래서 SSOT(<see cref="MigrationRules.ValueTransforms"/>) 에서 받아 쓴다.
    /// </para>
    /// </summary>
    /// <param name="srcCol">소스 컬럼명(규칙 판정용).</param>
    /// <param name="tgtCol">타겟 컬럼명(규칙 판정용).</param>
    /// <param name="tgtTable">타겟 테이블명 — 값 변환 규칙은 표별이다.</param>
    /// <param name="profile">타겟 세대. 구세대면 변환 없이 원값끼리 맞댄다.</param>
    private static bool MeansSame(object? a, object? b, string srcCol, string tgtCol,
                                  string tgtTable, TargetProfile profile)
    {
        // [NAIMS-ISSUE:COMMENT-EMPTY] COMMENT 는 '없음' 판정보다 <먼저> 본다.
        //   이관은 소스가 비어 있어도 말머리를 붙인다(ApplyCommentPrefix: 빈 값 → "[NAIMS-I]").
        //   '없음' 을 먼저 걸러 버리면 빈 소스 vs "[NAIMS-I]" 타겟이 <불일치>로 찍힌다 —
        //   실측 2026-08-20: 멀쩡히 이관된 행이 그 이유로 빨갛게 나왔다.
        //   둘 다 비었을 때만 같다고 보고, 그 밖에는 말머리를 붙여서 맞대 본다.
        if (MigrationRules.IsCommentColumn(tgtCol))
        {
            if (IsNone(a) && IsNone(b)) return true;
            var expect = MigrationRules.ApplyCommentPrefix(Convert.ToString(a) ?? "") ?? "";
            return string.Equals(expect.Trim(), (Convert.ToString(b) ?? "").Trim(),
                                 StringComparison.OrdinalIgnoreCase);
        }

        // [찾기:세대] 값 변환이 걸린 컬럼은 '없음' 판정보다 <먼저> 본다.
        //   신세대에서 DELETED 는 0 이 없음이 아니라 1(정상)·2(삭제) 다. IsNone 이 0 을
        //   '없음' 으로 먼저 걸러 버리면 소스 0 vs 타겟 1 이 "둘 다 없음" 으로 같다고 찍히거나,
        //   반대로 멀쩡한 변환이 불일치로 찍힌다 — 어느 쪽이든 표가 사실을 말하지 않는다.
        var xform = MigrationRules.ValueTransform(tgtTable, tgtCol);
        if (xform != null)
        {
            if (a is null or DBNull || b is null or DBNull)
                return (a is null or DBNull) && (b is null or DBNull);
            object? expect;
            try { expect = profile.Transform(tgtTable, tgtCol, a, onForbidden: _ => { }); }
            catch { return false; }          // 규칙에 없는 값 — 불일치로 드러낸다
            return ValueEquals(expect, b);
        }

        // 값 없음끼리는 같다. 레거시의 0·int.MaxValue 도 "없음" 이다.
        bool na = IsNone(a), nb = IsNone(b);
        if (na || nb) return na && nb;

        return ValueEquals(a, b);
    }

    /// <summary>레거시의 "값 없음" 표현들. 0 은 참조·시각 어느 쪽에서도 '없음' 이다.</summary>
    private static bool IsNone(object? v)
    {
        if (v is null or DBNull) return true;
        if (v is string s0) return s0.Trim().Length == 0;
        if (!IsNum(v)) return false;
        double d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
        return d == 0 || d == int.MaxValue;
    }

    /// <summary>소스 값과 타겟 값이 "의미상 같은지" 본다(단위·말머리는 위에서 이미 맞춰 온다).</summary>
    private static bool ValueEquals(object? a, object? b)
    {
        bool na = a is null or DBNull, nb = b is null or DBNull;
        if (na || nb) return na && nb;

        if (IsNum(a) && IsNum(b))
        {
            double da = Convert.ToDouble(a, CultureInfo.InvariantCulture);
            double db = Convert.ToDouble(b, CultureInfo.InvariantCulture);
            if (da == db) return true;
            double scale = Math.Max(Math.Abs(da), Math.Abs(db));
            return Math.Abs(da - db) <= Math.Max(1e-6, scale * 1e-6);
        }

        if (a is DateTime dta && b is DateTime dtb)
            return Math.Abs((dta - dtb).TotalSeconds) < 1.0;   // 초 미만 차이는 표기 차

        var sa = Convert.ToString(a, CultureInfo.InvariantCulture)?.Trim() ?? "";
        var sb = Convert.ToString(b, CultureInfo.InvariantCulture)?.Trim() ?? "";
        return string.Equals(sa, sb, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNum(object? v) =>
        v is byte or sbyte or short or ushort or int or uint or long or ulong
          or float or double or decimal;

    private static bool TryLong(object? v, out long r)
    {
        r = 0;
        if (v is null or DBNull) return false;
        try { r = Convert.ToInt64(v, CultureInfo.InvariantCulture); return true; }
        catch { return false; }
    }
}
