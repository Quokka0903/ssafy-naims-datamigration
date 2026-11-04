namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>덤프 복구 실행 옵션(화면 입력을 담는 값 객체).</summary>
public sealed class DumpRestoreOptions
{
    /// <summary>
    /// 복구 대상 경로. **파일 하나** 또는 **.dmp 가 든 폴더**(테이블별 다중 .DMP 일괄 복구) 둘 다 가능.
    /// 로컬 디스크 권장(서버가 읽을 수 있어야 함).
    /// </summary>
    public string DumpPath { get; set; } = "";

    /// <summary>imp/impdp 접속 문자열. 형식: user/pwd@host:port/service (DBA 권한 필요, 예: system/…@localhost:1522/NAIMS12).</summary>
    public string DbaConnect { get; set; } = "";

    /// <summary>재적재 대상 스키마(우리 도구가 붙는 스키마). 기본 LEGACYNAIMS.</summary>
    public string TargetSchema { get; set; } = "LEGACYNAIMS";

    /// <summary>
    /// 원본 스키마(classic imp 의 fromuser / Data Pump 의 remap 원본).
    /// 비우면: classic 은 레거시 관례상 <see cref="LegacyClassicOwner"/>(SYSTEM), Data Pump 는 대상과 동일로 가정.
    /// </summary>
    public string SourceSchema { get; set; } = "";

    /// <summary>사용자가 강제로 지정한 종류. Unknown 이면 파일 헤더로 자동 판별.</summary>
    public OracleDumpKind ForcedKind { get; set; } = OracleDumpKind.Unknown;

    /// <summary>재적재 전 대상 스키마 정리 방식. 기본 None(빈 스키마 첫 복구 전제).</summary>
    public RestoreCleanMode CleanMode { get; set; } = RestoreCleanMode.None;
}
