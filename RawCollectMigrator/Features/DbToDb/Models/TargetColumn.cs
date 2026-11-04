namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>타겟(NAIMS2, MsSQL) 컬럼 한 개의 메타데이터.</summary>
public sealed class TargetColumn
{
    public string Name { get; init; } = "";
    public string DataType { get; init; } = "";     // int / varchar / bigint / varbinary / datetime2 ...
    public int MaxLength { get; init; }              // 문자/이진 최대길이 (-1 = max)
    public bool IsNullable { get; init; }
    public bool IsIdentity { get; init; }
    public bool IsComputed { get; init; }
    public bool HasDefault { get; init; }
    public int Ordinal { get; init; }

    /// <summary>활성 FK 제약이 참조하는 부모 테이블/컬럼. 제약이 없으면 빈 문자열.</summary>
    public string FkParentTable { get; set; } = "";
    public string FkParentColumn { get; set; } = "";

    /// <summary>활성화된 FK 제약이 걸린 컬럼인지.</summary>
    public bool HasForeignKey => FkParentTable.Length > 0;

    /// <summary>
    /// 부모 테이블에 키가 0 인 행이 실제로 있는지.
    /// NAIMS2 는 일부 참조 테이블에 RECORD_ID=0 "참조 없음" 센티넬 행을 두고 있어,
    /// 그런 경우에만 레거시 0 을 그대로 넣을 수 있다. 없으면 FK 위반이 된다.
    /// </summary>
    public bool FkParentHasZeroRow { get; set; }

    /// <summary>레거시 0("참조 없음")을 그대로 INSERT 해도 되는 컬럼인지.</summary>
    public bool AllowsZeroReference => !HasForeignKey || FkParentHasZeroRow;

    /// <summary>INSERT 목록에 포함할 수 있는 컬럼인지 (IDENTITY·계산 컬럼 제외).</summary>
    public bool IsInsertable => !IsIdentity && !IsComputed;
}
