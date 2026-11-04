namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>레거시 .grm 파싱 결과.</summary>
public sealed class LegacyGrm
{
    public LegacyGrmKind Kind { get; init; }
    public string FilePath { get; init; } = "";
    public long FileSize { get; init; }
    public string? Error { get; init; }

    /// <summary>"L"/"V"/"D" — LOFAR / VERNIER / DEMON. AI 스니펫은 빈 값.</summary>
    public string GramTag { get; init; } = "";

    public DateTime? DetDate { get; init; }
    public long StartTimeMs { get; init; }
    public long EndTimeMs { get; init; }
    public float StartFreq { get; init; }
    public float EndFreq { get; init; }
    public float Resolution { get; init; }
    public int FrameCount { get; init; }
    public int BinCount { get; init; }
    public float IntegralTime { get; init; }
    public float UpdateTime { get; init; }
    public string Comment { get; init; } = "";

    // AI 스니펫 전용
    public string AudioSnippetFileName { get; init; } = "";
    public int EventId { get; init; }
    public string DetSonar { get; init; } = "";

    public int HeaderSize { get; init; }

    /// <summary>
    /// 역산된 진폭 float[FrameCount × BinCount].
    ///
    /// NB(L/V/D) : <b>선형(로그 적용 전)</b> 값 — 레거시 저장 3단(선형→log10→×A+B)을 모두 되돌린다.
    /// AI(A0)    : dB 영역 값 — AR 그램은 전시식이 <c>(val+12)/18×255</c> 라 로그를 되돌리지 않는다.
    /// RawFloat  : 원본 그대로(변환 없음).
    /// </summary>
    public float[] Amplitude { get; init; } = Array.Empty<float>();

    /// <summary>역산에 실제로 쓴 A/B 스케일과 그 출처(.set 경로 또는 "기본값").</summary>
    public float UsedAScale { get; init; }
    public float UsedBScale { get; init; }
    public string ScaleSource { get; init; } = "";

    /// <summary>원본 BYTE 값 보존 (전시 검증용).</summary>
    public byte[] RawBody { get; init; } = Array.Empty<byte>();

    /// <summary>LOFAR 전용 ALI 블록 (없으면 null).</summary>
    public byte[]? Ali { get; init; }

    public bool Ok => Error == null && Kind != LegacyGrmKind.Unknown;

    public string KindText => Kind switch
    {
        LegacyGrmKind.NbSnippet => "레거시 NB 스니펫 (128B 헤더)",
        LegacyGrmKind.AiSnippet => "레거시 AI 스니펫 (216B 헤더)",
        LegacyGrmKind.RawFloat  => "헤더 없는 float[] 스니펫 (정밀분석)",
        LegacyGrmKind.R8        => "신규 R8 (66B 헤더)",
        _ => "미상"
    };
}
