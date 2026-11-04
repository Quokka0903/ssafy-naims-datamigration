namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>협대역 정밀신호처리파라미터(.set).</summary>
public sealed class NbParameterSet
{
    public int SamplingFreq { get; set; }
    public int LofarBand { get; set; }
    /// <summary>창 함수 이름(원문)</summary>
    public string WindowName { get; set; } = "";
    public NbWindowKind WindowKind { get; set; }
    public int KaiserBessel { get; set; }
    public int Overlap { get; set; }
    /// <summary>파일에 적힌 FFT 크기</summary>
    public int FftSizeFromFile { get; set; }
    /// <summary>실제로 쓰는 FFT 크기 — C++ 와 같이 4096 고정</summary>
    public int FftSizeEffective { get; set; }
    /// <summary>잡음 정규화 이름(원문)</summary>
    public string NoiseNormalizationName { get; set; } = "";
    public NbNoiseNormalizationKind NoiseNormalizationKind { get; set; }
    public int WindowSize { get; set; }
    public int WindowGapSize { get; set; }
    public int ShearingThreshold { get; set; }
    public double LinearIntegrationTime { get; set; }
    public int LinearIntegrationNum { get; set; }
    public double ExpIntegrationTime { get; set; }
    public int ExpIntegrationNum { get; set; }
    public List<NbVernierParameter> VernierParameters { get; } = new();
    public List<NbDemonParameter> DemonParameters { get; } = new();
    public double AScale { get; set; }
    public double BScale { get; set; }
}
