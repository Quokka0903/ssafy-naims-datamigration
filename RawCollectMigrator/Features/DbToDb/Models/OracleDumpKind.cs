namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>Oracle 덤프의 산출 도구 종류. imp/impdp 선택을 가른다.</summary>
public enum OracleDumpKind
{
    /// <summary>판별 실패(파일 없음/너무 작음). 사용자가 종류를 골라야 한다.</summary>
    Unknown,
    /// <summary>classic exp 산출물 → imp.exe 로 복구.</summary>
    ClassicExp,
    /// <summary>Data Pump expdp 산출물 → impdp.exe 로 복구.</summary>
    DataPump
}
