using RawCollectMigrator.Features.DbToDb.Services;

namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>테이블 한 건의 이관 계획.</summary>
public sealed class TablePlan
{
    /// <summary>부모 INSERT 직후 산출해 넣는 자식행(없으면 null).</summary>
    public DerivedChildSpec? DerivedChild { get; init; }

    public required string SourceTable { get; init; }
    public required string TargetTable { get; init; }

    /// <summary>소스의 기본키 컬럼. IdRemapper 등록에 쓴다.</summary>
    public required string SourcePk { get; init; }

    /// <summary>FK 의존 관계. 이 목록이 이관 순서를 결정한다.</summary>
    public IReadOnlyList<ForeignKeyLink> ForeignKeys { get; init; } = Array.Empty<ForeignKeyLink>();

    public ReusePolicy Reuse { get; init; } = ReusePolicy.InsertAlways;

    /// <summary>재사용 판정에 쓰는 자연키. 소스/타겟 각각의 컬럼명.</summary>
    public string SourceKeyColumn { get; init; } = "";
    public string TargetKeyColumn { get; init; } = "";

    /// <summary>
    /// 부모 단위 멱등의 기준 FK(소스 컬럼명). CLASS 서브트리 계보의 부모를 가리킨다.
    /// 이 부모가 이번 실행에서 "재사용(기존)"으로 판정되면 자식도 이미 이관된 것으로 보고 스킵한다.
    /// (공유 참조 FK — COUNTRY/WEAPON/NB_SNIPPET/ACTIVE_SONAR — 는 여기 두지 않는다.)
    /// ForeignKeys 안에 같은 SourceColumn 의 FK 가 있어야 한다.
    /// </summary>
    public string SubtreeParentColumn { get; init; } = "";

    /// <summary>
    /// 복합 자연키 dedup 에 쓰는 타겟 식별 컬럼(부모 FK 제외). 비어 있지 않으면,
    /// INSERT 전에 (부모 FK + 이 컬럼들)로 타겟을 조회해 이미 있으면 재사용한다.
    /// 키가 뚜렷한 자식(HARMONICS·TR_FRAME·TRANSIENT)에만 설정한다.
    /// </summary>
    public IReadOnlyList<string> DedupKeyColumns { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 키 컬럼 하나가 빈 문자열인 행에 한해 대조 키를 바꾸는 규칙(<see cref="BlankKeyFallback"/>). 없으면 null —
    /// 그러면 키가 빈 행은 종전처럼 대조하지 않고 INSERT 한다.
    /// </summary>
    public BlankKeyFallback? BlankKeyFallback { get; init; }

    /// <summary>
    /// 링크(매핑) 테이블 전용 멱등. 이 테이블의 존재 의의는 "옮긴 부모들의 연관관계 보존"이므로,
    /// 부모 단위 스킵을 쓰지 않고 **모든 FK의 타겟 값(튜플)** 으로 대조한다.
    /// 같은 FK 조합이 이미 있으면 재사용(스킵), 없으면 INSERT — 부모가 기존이든 신규든
    /// 관계는 항상 채운다. (SIG_SNIPPET·FRAME_SNIPPET 등 순수 링크 테이블에 설정)
    /// </summary>
    public bool DedupByForeignKeys { get; init; }

    /// <summary>이 테이블이 복호화를 필요로 하는지 (CryptoContext 기준).</summary>
    public bool NeedsDecryption => CryptoContext.RequiresDecryption(SourceTable);

    public string Note { get; init; } = "";

    /// <summary>위상 정렬 결과 단계(1부터). BuildOrder 가 채운다.</summary>
    public int Level { get; internal set; }
}
