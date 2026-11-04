using System.Data.Common;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>Oracle 이름 컬럼 복호화 식 찾기: 후보 함수 · 식을 표본에 돌려 읽히는 정도로 채점한다.</summary>
public sealed partial class CryptoContext
{
    // ─────────────────────────────────────────────────────────────
    //  1-Oracle) 현장 Oracle 암호화 추출·적용
    // ─────────────────────────────────────────────────────────────

    /// <summary>텍스트가 대부분 출력 가능한 문자인지 (복호화 성공 판정용).</summary>
    private static bool IsReadableText(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        int printable = 0;
        foreach (var ch in s)
            if (ch == '\t' || !char.IsControl(ch)) printable++;
        return printable >= s.Length * 0.8;
    }

    /// <summary>
    /// 판독 가능성 점수(0~1). ASCII·한글 등 실제 글자는 가점, 제어문자와
    /// 디코드 실패표식(U+FFFD)은 감점한다. 여러 후보 복호화 식 중 "가장 잘 읽히는" 것을
    /// 고르는 데 쓴다 — 문자셋/복호화 방식이 무엇이든 결과 품질로 판정하므로 동적 대응이 된다.
    /// </summary>
    private static double ReadabilityScore(string? s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        double good = 0, bad = 0;
        foreach (var ch in s)
        {
            if (ch == '�') { bad += 3; continue; }                // 문자셋 오해석 표식
            if (ch == ' ' || ch == '\t') { good += 1; continue; } // 패딩 공백
            if (char.IsControl(ch)) { bad += 2; continue; }       // 암호문/깨진 바이트
            if (ch >= '가' && ch <= '힣') { good += 2; continue; } // 완성형 한글 — 강한 가점
            if (ch >= '一' && ch <= '鿿') { good += 2; continue; } // 한자
            if (ch >= '\u0080' && ch <= '\u00FF') { bad += 1; continue; }  // Latin-1 상위(U+0080~U+00FF, 비가시 리터럴 금지) = 모지바케 흔적
            good += 1;                                            // ASCII 글자·숫자·기호
        }
        double total = good + bad;
        return total == 0 ? 0 : good / total;
    }

    /// <summary>OracleDecryptTemplate 이 표본 한 건에서 실제 평문을 돌려주는지 검증.</summary>
    private static async Task<bool> ValidateOracleTemplateAsync(string connStr, DbConnectionMode mode, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(OracleDecryptTemplate)) return false;
        try
        {
            await using var cn = DbProvider.CreateConnection(DbProviderKind.Oracle, mode, connStr);
            await cn.OpenAsync(ct);
            var expr = OracleDecryptTemplate!.Replace("{col}", "CLASS_NAME");
            await using var cmd = cn.CreateCommand();
            cmd.CommandText = $"SELECT {expr} FROM CLASSES WHERE CLASS_NAME IS NOT NULL AND ROWNUM <= 1";
            var v = await cmd.ExecuteScalarAsync(ct);
            return v != null && v != DBNull.Value && IsReadableText(Convert.ToString(v));
        }
        catch (OperationCanceledException) { throw; }   // 취소를 "검증 실패"로 오진하지 않는다
        catch { return false; }
    }

    // [NAIMS-ISSUE:ORACLE-CRYPTO-DISCOVER] Oracle RAW 이름 복호화식 자동 추출
    /// <summary>
    /// 현장 Oracle 에서 CLASSES.CLASS_NAME(RAW) 을 평문으로 되돌리는 복호화 함수/식을 찾아
    /// OracleDecryptTemplate 에 적용한다. all_source 의 후보 함수를 나열·덤프(추출)하고,
    /// 각 후보 식을 표본 한 건에 적용해 평문이 나오면 채택한다. 성공 시 true.
    /// 읽기 전용(SELECT + 함수 호출)만 수행한다.
    /// </summary>
    public static async Task<bool> DiscoverOracleCryptoAsync(
        string oracleConnStr, DbConnectionMode mode, Action<string> log, CancellationToken ct = default)
    {
        log("═══ Oracle 암호화 추출 시작 ═══");
        await using var cn = DbProvider.CreateConnection(DbProviderKind.Oracle, mode, oracleConnStr);
        try { await cn.OpenAsync(ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { log("  접속 실패: " + ex.Message); return false; }

        var candidates = await ListDecryptCandidatesAsync(cn, log, ct);
        await DumpCandidateSourcesAsync(cn, mode, candidates, log, ct);
        var sampleCols = await LoadSampleColumnsAsync(cn, ct);
        log("  표본 컬럼: " + string.Join(", ", sampleCols));
        var templates = BuildDecryptTemplates(candidates);

        // 4) 각 식을 표본(여러 컬럼 × 여러 행)에 적용해 판독 점수를 매기고 최고점을 채택한다.
        //    결과 품질로만 판정하므로 — 문자셋이든 복호화 함수든 DES든 — 방식에 상관없이 동적 대응된다.
        string? best = null; double bestScore = 0; string bestSample = "";
        foreach (var t in templates.Distinct())
        {
            if (await ScoreTemplateAsync(cn, t, sampleCols, log, ct) is not { } scored) continue;
            if (scored.Score > bestScore) { bestScore = scored.Score; best = t; bestSample = scored.Sample; }
        }

        // 5) 최고점이 임계값 이상이면 채택. 방식(암호화 아님 vs 복호화 함수)을 구분해 안내한다.
        const double Threshold = 0.90;
        if (best != null && bestScore >= Threshold)
        {
            OracleDecryptTemplate = best;
            bool plain = best.StartsWith("UTL_I18N.RAW_TO_CHAR({col}", StringComparison.Ordinal)
                      || best == "UTL_RAW.CAST_TO_VARCHAR2({col})";
            log($"  ✅ 채택: {best}   (점수 {bestScore:F2}, 표본 \"{Trunc(bestSample, 40)}\")");
            log(plain
                ? "═══ 암호화가 아니라 RAW 문자셋 저장 — 문자셋 디코드만 적용. 이후 이관에 자동 적용 ═══"
                : "═══ 복호화 식 발견 — 이후 이관에 자동 적용 ═══");
            return true;
        }

        log($"═══ 추출 실패 — 최고 점수 {bestScore:F2} < {Threshold:F2}. " +
            "위 소스 덤프를 보고 복호화 식을 수동 지정해야 할 수 있음 ═══");
        return false;
    }

    /// <summary>1) 후보 복호화 오브젝트(DECRYPT · DES · CRYPT 이름의 함수 · 패키지)를 나열한다.</summary>
    private static async Task<List<(string Owner, string Name)>> ListDecryptCandidatesAsync(
        DbConnection cn, Action<string> log, CancellationToken ct)
    {
        // 1) 후보 복호화 오브젝트 나열
        var candidates = new List<(string Owner, string Name)>();
        try
        {
            await using var cmd = cn.CreateCommand();
            cmd.CommandText =
                "SELECT owner, object_name FROM all_objects " +
                "WHERE object_type IN ('FUNCTION','PACKAGE') " +
                "AND (UPPER(object_name) LIKE '%DECRYPT%' OR UPPER(object_name) LIKE '%DES%' " +
                "OR UPPER(object_name) LIKE '%CRYPT%') ORDER BY owner, object_name";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                candidates.Add((Convert.ToString(r.GetValue(0)) ?? "", Convert.ToString(r.GetValue(1)) ?? ""));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { log("  후보 조회 오류: " + ex.Message); }
        return candidates;
    }

    /// <summary>후보 소스 앞부분 덤프 — 알고리즘/키 육안 확인용(추출).</summary>
    private static async Task DumpCandidateSourcesAsync(
        DbConnection cn, DbConnectionMode mode, List<(string Owner, string Name)> candidates, Action<string> log,
        CancellationToken ct)
    {
        if (candidates.Count == 0)
            log("  복호화 관련 함수/패키지를 못 찾음 (권한 부족이거나 이름이 다를 수 있음).");
        else
        {
            log($"  후보 {candidates.Count}개: " + string.Join(", ", candidates.Select(c => $"{c.Owner}.{c.Name}")));
            // 소스 앞부분 덤프 — 알고리즘/키 육안 확인용(추출)
            foreach (var (owner, name) in candidates.Take(4))
            {
                try
                {
                    await using var sc = cn.CreateCommand();
                    // ODBC 는 위치 기반 '?', 다이렉트 Oracle 은 명명 ':o'/':n'.
                    // (Oracle 관리형 드라이버는 기본 위치 바인딩이라 이름은 라벨용일 뿐)
                    string oMark = DbProvider.ParamMarker(DbProviderKind.Oracle, mode, "o");
                    string nMark = DbProvider.ParamMarker(DbProviderKind.Oracle, mode, "n");
                    sc.CommandText = $"SELECT text FROM all_source WHERE owner={oMark} AND name={nMark} ORDER BY line";
                    AddParam(sc, "o", owner); AddParam(sc, "n", name);
                    await using var sr = await sc.ExecuteReaderAsync(ct);
                    int ln = 0;
                    log($"  ── {owner}.{name} 소스 ──");
                    while (await sr.ReadAsync(ct) && ln++ < 30)
                        log("    " + (Convert.ToString(sr.GetValue(0)) ?? "").TrimEnd());
                }
                catch (OperationCanceledException) { throw; }
                catch { /* 소스 열람 권한 없을 수 있음 */ }
            }
        }
    }

    /// <summary>2) 표본 컬럼 — CLASSES 의 RAW 컬럼. 못 찾으면 CLASS_NAME.</summary>
    private static async Task<List<string>> LoadSampleColumnsAsync(DbConnection cn, CancellationToken ct)
    {
        // 2) 표본 컬럼 결정 — CLASSES 의 RAW 컬럼(암호화/원문 후보)을 동적으로 찾는다.
        //    한글이 든 _K 컬럼을 포함해야 문자셋 정확도까지 제대로 검증된다.
        var sampleCols = new List<string>();
        try
        {
            await using var cc = cn.CreateCommand();
            cc.CommandText =
                "SELECT column_name FROM user_tab_columns " +
                "WHERE table_name='CLASSES' AND data_type='RAW' ORDER BY column_id";
            await using var cr = await cc.ExecuteReaderAsync(ct);
            while (await cr.ReadAsync(ct)) sampleCols.Add(Convert.ToString(cr.GetValue(0)) ?? "");
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        if (sampleCols.Count == 0) sampleCols.Add("CLASS_NAME");
        return sampleCols;
    }

    /// <summary>3) 후보 복호화/디코드 식(문자셋 디코드 · 알려진 CRYPTO 패턴 · 발견 함수 · DES_DECRYPT).</summary>
    private static List<string> BuildDecryptTemplates(List<(string Owner, string Name)> candidates)
    {
        // 3) 후보 복호화/디코드 식 구성 — 무엇이 맞는지 미리 알 수 없으므로 넓게 깔고 점수로 고른다.
        //    (가) 문자셋 디코드: 이름이 암호화가 아니라 레거시 코드페이지 RAW 로 저장된 경우.
        //         현장마다 코드페이지가 다를 수 있어 CP949/EUC-KR/UTF8/Latin 을 모두 시도한다.
        //    (나) 발견된 복호화 함수: all_objects 에서 찾은 DECRYPT/CRYPT/DES 이름 함수.
        //    (다) 관례적 DES_DECRYPT.
        var templates = new List<string>();
        foreach (var cs in new[] { "KO16MSWIN949", "KO16KSC5601", "AL32UTF8", "WE8MSWIN1252" })
            templates.Add($"UTL_I18N.RAW_TO_CHAR({{col}}, '{cs}')");
        templates.Add("UTL_RAW.CAST_TO_VARCHAR2({col})");   // DB 문자셋 그대로 캐스팅

        // 레거시 실측(USPASK_CDMU): 이름은 스키마 패키지 CRYPTO 의 DECRYPT 로 푼다.
        // all_objects 엔 패키지만 보이고 DECRYPT 는 서브프로그램이라, 후보 나열만으론
        // 'CRYPTO.DECRYPT(col)' 을 못 만든다 → 알려진 패턴을 우선 후보로 직접 넣는다.
        templates.Add("CRYPTO.DECRYPT({col})");
        templates.Add("UTL_I18N.RAW_TO_CHAR(CRYPTO.DECRYPT({col}), 'AL32UTF8')");
        templates.Add("UTL_I18N.RAW_TO_CHAR(CRYPTO.DECRYPT({col}), 'KO16MSWIN949')");
        // ★ RAW(200) 저장인 경우: CRYPTO.DECRYPT 입력을 먼저 VARCHAR2 로 캐스팅해야 한다.
        //    (RAW 를 직접 넘기면 암묵 RAW→HEX 문자열 변환이 일어나 복호가 깨진다)
        templates.Add("CRYPTO.DECRYPT(UTL_RAW.CAST_TO_VARCHAR2({col}))");

        foreach (var (owner, name) in candidates)
        {
            // 함수(standalone)일 수도, 패키지일 수도 있으므로 두 형태 모두 시도한다.
            templates.Add($"{owner}.{name}({{col}})");
            templates.Add($"UTL_RAW.CAST_TO_VARCHAR2({owner}.{name}({{col}}))");
            templates.Add($"UTL_I18N.RAW_TO_CHAR({owner}.{name}({{col}}), 'KO16MSWIN949')");
            templates.Add($"{name}({{col}})");
            // 패키지.함수(DECRYPT) 형태
            templates.Add($"{owner}.{name}.DECRYPT({{col}})");
            templates.Add($"{name}.DECRYPT({{col}})");
            templates.Add($"UTL_I18N.RAW_TO_CHAR({name}.DECRYPT({{col}}), 'AL32UTF8')");
            // RAW 저장 대응: 입력을 VARCHAR2 로 캐스팅한 형태
            templates.Add($"{owner}.{name}.DECRYPT(UTL_RAW.CAST_TO_VARCHAR2({{col}}))");
            templates.Add($"{name}.DECRYPT(UTL_RAW.CAST_TO_VARCHAR2({{col}}))");
        }
        templates.Add("DES_DECRYPT({col})");
        templates.Add("UTL_RAW.CAST_TO_VARCHAR2(DES_DECRYPT({col}))");
        return templates;
    }

    /// <summary>식 하나를 표본에 적용해 평균 판독 점수와 첫 표본을 낸다. 실행 오류면 로그만 남기고 null.</summary>
    private static async Task<(double Score, string Sample)?> ScoreTemplateAsync(
        DbConnection cn, string t, List<string> sampleCols, Action<string> log, CancellationToken ct)
    {
        try
        {
            var exprs = sampleCols.Select(c =>
                t.Replace("{col}", DbProvider.QuoteColumn(DbProviderKind.Oracle, c)));
            await using var cmd = cn.CreateCommand();
            cmd.CommandText = $"SELECT {string.Join(", ", exprs)} FROM CLASSES WHERE ROWNUM <= 5";
            await using var rr = await cmd.ExecuteReaderAsync(ct);

            double sum = 0; int n = 0; string firstSample = "";
            while (await rr.ReadAsync(ct))
                for (int i = 0; i < rr.FieldCount; i++)
                {
                    if (rr.IsDBNull(i)) continue;
                    var val = (Convert.ToString(rr.GetValue(i)) ?? "").TrimEnd();
                    if (val.Length == 0) continue;
                    sum += ReadabilityScore(val); n++;
                    if (firstSample.Length == 0) firstSample = val;
                }
            double score = n == 0 ? 0 : sum / n;
            log($"  · {t} → 점수 {score:F2}"
                + (n > 0 ? $"  표본 \"{Trunc(firstSample, 24)}\"" : "  (표본 없음)"));
            return (score, firstSample);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { log($"  · {t} → 오류: {Trunc(ex.Message, 50)}"); return null; }
    }
}
