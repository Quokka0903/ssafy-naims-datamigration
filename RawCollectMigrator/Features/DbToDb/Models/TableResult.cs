using System.Data;

namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>테이블 한 건의 이관 결과.</summary>
public sealed class TableResult
{
    public string Source { get; init; } = "";
    public string Target { get; init; } = "";
    public int SourceRows { get; set; }
    public int Inserted { get; set; }
    public int Reused { get; set; }
    public int Skipped { get; set; }
    public bool Blocked { get; set; }
    public List<string> Errors { get; } = new();

    /// <summary>소스 PK 컬럼명 — 결과 창의 레코드 대조 조회에 쓴다.</summary>
    public string SourcePk { get; set; } = "";

    /// <summary>부모 INSERT 뒤 산출해 넣은 자식행 수(AI 스펙트로그램 등).</summary>
    public int DerivedChildren { get; set; }

    /// <summary>
    /// 산출 자식행 INSERT 가 예외로 실패한 건수. 오류 표본(<see cref="Errors"/>)은 상한에서 멈추지만 이 수는 멈추지 않는다 —
    /// 부모는 이미 적재로 세었고 재실행에서 부모가 재사용되면 자식이 다시 만들어지지 않으므로, 센 수가 없으면 영구 누락이 안 보인다.
    /// </summary>
    public int DerivedChildFailures { get; set; }

    /// <summary>
    /// 이번 실행에서 타겟 행이 확정된 (소스 PK → 타겟 RECORD_ID) 짝. 이관 처리 순서 그대로다.
    /// 부모단위 스킵·링크 재사용처럼 타겟 RECORD_ID 를 모르는 행은 들어가지 않는다.
    /// </summary>
    public List<(long Src, long Tgt)> IdPairs { get; } = new();

    // [NAIMS-ISSUE:GATE-METRICS] 게이트 자동 채점을 위한 계측
    //   예전에는 스킵 사유가 문자열 메시지로만 남아, "무엇 때문에 몇 건이 빠졌는지"를
    //   기계가 판정할 수 없었다. 원버튼 파이프라인이 Commit 진행 여부를 스스로 판단하려면
    //   사유별 건수가 수치로 있어야 한다.
    /// <summary>스킵 사유 분류별 건수(FK-부모미이관 / 타입변환 / NOTNULL-값없음 …).</summary>
    public Dictionary<string, int> SkipReasons { get; } = new(StringComparer.Ordinal);

    /// <summary>이번 실행에서 "기존 행 재사용"으로 판정된 소스 PK 집합(신규/재사용 구분용).</summary>
    public HashSet<long> ReusedSourcePks { get; } = new();

    // [찾기:충돌해결]
    /// <summary>
    /// 멱등 충돌 — 타겟에 부합하는 행이 이미 있고 <b>값이 다른</b> 건.
    /// 값까지 같으면 정할 것이 없으므로 담지 않는다(정할 것만 사람에게 보인다).
    /// </summary>
    public List<ConflictRef> Conflicts { get; } = new();

    public List<FrameDuplicateCandidate> FrameDuplicateCandidates { get; } = new();
    public int PendingFrameDuplicateCount { get; set; }

    /// <summary>덮어쓰기·새 값으로 <b>실제 갱신한</b> 행 수.</summary>
    public int Overwritten { get; set; }

    /// <summary>부모단위 스킵에서 "타겟 자식이 소스보다 적음"(부분 누락 의심) 경고 건수.</summary>
    public int PartialSkipWarnings { get; set; }

    /// <summary>타겟에 없어서 비활성화된 dedup 키 컬럼 수(재실행 중복 위험 지표).</summary>
    public int DedupDisabledColumns { get; set; }

    /// <summary>키 값이 비어 dedup 대조를 못한 컬럼 경고 건수(재실행 중복 위험 지표).</summary>
    public int DedupUnusableWarnings { get; set; }

    /// <summary>시각 단위 변환 결과가 "하루 범위"를 벗어난 건수(소스 단위 오해 의심).</summary>
    public int TimeOfDayRangeWarnings { get; set; }

    /// <summary>참조 파일이 없어 빈 blob 으로 적재한 값의 수(행이 아니라 파일 단위).</summary>
    public int EmptyFileRows { get; set; }

    // [NAIMS-ISSUE:EMPTY-ON-MISSING] "빈 값으로 넣었다" 는 총계만으로는 나중에 못 찾는다.
    //   파일을 확보해 다시 채울 때 어느 행이 대상인지 특정할 수 있어야 하므로 소스 PK 까지 남긴다.
    //   이게 없으면 DATALENGTH(blob)=0 으로 DB 를 뒤지는 수밖에 없다.
    /// <summary>참조 파일이 없어 빈 blob 으로 적재한 행 목록(소스 PK, 종류, 파일명).</summary>
    public List<(long SourcePk, string Kind, string FileName)> MissingFileRefs { get; } = new();

    // [NAIMS-ISSUE:MANUAL-FK] 사람이 부모를 골라 줘야 하는 행 목록.
    /// <summary>부모를 못 찾아 스킵된 행(소스 PK, FK 컬럼, 부모 소스테이블, 소스 FK 값, 사유).</summary>
    public List<(long SourcePk, string FkColumn, string ParentTable, long RawFk, string Reason)> UnresolvedFks { get; } = new();

    /// <summary>
    /// 테이블 하나가 통째로 이관되지 못했음을 기록한다 — 사유 문구(Errors)와 게이트가 판정하는 분류(<see cref="SkipKind.TableFailed"/>)를
    /// 함께 남긴다. 행 스킵이 아니므로 <see cref="Skipped"/>(스킵률)는 늘리지 않는다.
    /// </summary>
    public void RecordTableFailure(string message)
    {
        Errors.Add(message);
        AddSkipReason(SkipKind.TableFailed);
    }

    /// <summary>스킵 사유 1건을 분류에 누적한다.</summary>
    public void AddSkipReason(string category)
    {
        var k = string.IsNullOrEmpty(category) ? "기타" : category;
        SkipReasons[k] = SkipReasons.TryGetValue(k, out var n) ? n + 1 : 1;
    }

    /// <summary>사유 분류를 "분류=건수" 형태로 이어 붙인다(로그·보고서용).</summary>
    public string SkipBreakdown =>
        SkipReasons.Count == 0 ? "" :
        string.Join(", ", SkipReasons.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}={kv.Value}"));

    public string Summary =>
        Blocked ? $"{Source} → {Target}: 차단됨"
                : $"{Source} → {Target}: 소스 {SourceRows} / 적재 {Inserted} / 재사용 {Reused} / 건너뜀 {Skipped}"
                  + (DerivedChildren > 0 ? $" / 산출자식 {DerivedChildren}" : "")
                  + (DerivedChildFailures > 0 ? $" / 산출자식 실패 {DerivedChildFailures}" : "")
                  + (Errors.Count > 0 ? $" / 오류 {Errors.Count}" : "")
                  + (SkipReasons.Count > 0 ? $"   [{SkipBreakdown}]" : "");
}
