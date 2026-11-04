namespace RawCollectMigrator.Features.DbToDb.Models;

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
