namespace RawCollectMigrator.Features.DbToDb.Models;

// [찾기:타겟판정]
/// <summary>
/// 타겟 DB 를 이관 대상으로 쓸 수 없다고 판정했을 때의 바탕 예외.
/// 세대가 섞였을 때(<see cref="MixedSchemaGenerationException"/>)와 NAIMS2 가 아닐 때
/// (<see cref="TargetNotNaims2Exception"/>)를 사전점검이 한 자리에서 받아 "이관 불가" 로 보고하게 한다.
/// </summary>
public abstract class TargetSchemaException : Exception
{
    public IReadOnlyList<GenerationProbeResult> Probes { get; }

    protected TargetSchemaException(string message, IReadOnlyList<GenerationProbeResult> probes)
        : base(message)
    {
        Probes = probes;
    }
}

// [찾기:타겟판정] [NAIMS-ISSUE:TARGET-NOT-NAIMS2]
/// <summary>
/// 타겟이 NAIMS2 DB 가 아니다 — 시스템 DB(master 등)이거나 NAIMS2 표가 하나도 없다.
///
/// <para><b>왜 따로 두나 (2026-12-01 실측).</b> 연결 탐색 창에서 서버만 고르면 접속문자열이
/// <c>Database=master</c> 로 만들어졌고, 세대 프로브는 표가 없는 것을 "프로브 0/4 = 구세대(Legacy0)" 로
/// 읽었다. 그 뒤 매핑이 22개 표 전부 "타겟 스키마 없음" 으로 무너졌는데, G1 은 "전체 이관 준비 완료" 로
/// 통과시켰다. "구세대" 와 "NAIMS2 가 아님" 은 다른 판정이므로 갈라서 막는다.</para>
/// </summary>
public sealed class TargetNotNaims2Exception : TargetSchemaException
{
    public TargetNotNaims2Exception(string message, IReadOnlyList<GenerationProbeResult> probes)
        : base(message, probes) { }
}
