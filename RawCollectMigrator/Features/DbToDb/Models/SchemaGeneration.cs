namespace RawCollectMigrator.Features.DbToDb
{
    /// <summary>
    /// 타겟 NAIMS2 스키마의 세대.
    ///
    /// <para>
    /// 261103 종합묶음 1~7 로 스키마가 갈렸고, 환경마다 적용 상태가 다르다(2026-11-04 실측):
    /// 개발 DB 는 적용됨, 로컬 시험 DB·현장 폐쇄망은 미적용.
    /// 그래서 <b>이관 직전에 그 자리에서 재고</b> 판정한다 — 한쪽 규약을 코드에 박아 두지 않는다.
    /// </para>
    /// </summary>
    public enum SchemaGeneration
    {
        /// <summary>묶음 미적용. 거리 km·ENUM 0-based·DELETED 0/1.</summary>
        Legacy0,

        /// <summary>묶음 1~7 적용. 거리 m·ENUM 1-based·DELETED 1/2.</summary>
        Final1,
    }

    /// <summary>프로브 한 건의 측정 결과.</summary>
    public sealed record GenerationProbeResult(string Id, string Table, string Column, string Bundle, bool Present)
    {
        public override string ToString() => $"{Id}({Table}.{Column}) = {(Present ? "있음" : "없음")}";
    }

    /// <summary>세대 판정이 섞인 상태로 나왔을 때 던진다 — 조용히 한쪽으로 가정하지 않는다.</summary>
    public sealed class MixedSchemaGenerationException : Exception
    {
        public IReadOnlyList<GenerationProbeResult> Probes { get; }

        public MixedSchemaGenerationException(string message, IReadOnlyList<GenerationProbeResult> probes)
            : base(message)
        {
            Probes = probes;
        }
    }
}
