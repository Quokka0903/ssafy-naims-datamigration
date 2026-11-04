namespace RawCollectMigrator.Features.ExtractRaw.Models;

/// <summary>
/// 이벤트 하위 세그먼트 모델(열람 전용). 원본 SPSlist의 개별 세그먼트 행에 대응.
/// 주파수/변조/탐지유형 등 세그먼트 단위 특성을 그리드에 표시.
/// </summary>
public sealed class SdSegment
{
    /// <summary>그리드 표시용 순번(0-base).</summary>
    public int Index { get; set; }
    /// <summary>세그먼트 고유 ID. 원본 SPSlist의 SegmentID.</summary>
    public int SegmentID { get; set; }
    /// <summary>세그먼트 시작 시각(저장 단위는 이벤트와 동일).</summary>
    public long StartTime { get; set; }
    /// <summary>세그먼트 종료 시각.</summary>
    public long EndTime { get; set; }
    /// <summary>세그먼트 길이(raw). FrameCount = Length / 15625 규약.</summary>
    public long Length { get; set; }
    /// <summary>LDA(Line Detection Array) 좌표 X 성분.</summary>
    public double LDAx { get; set; }
    /// <summary>LDA 좌표 Y 성분.</summary>
    public double LDAy { get; set; }
    /// <summary>탐지 유형 코드값. 1=AI, 2=TR, 그 외=원본 코드(<see cref="DetTypeText"/> 참조).</summary>
    public int DetectingType { get; set; }
    /// <summary>세그먼트 프레임 수(Length / 15625).</summary>
    public int FrameCount { get; set; }
    /// <summary>시작 주파수(Hz).</summary>
    public double StartFreq { get; set; }
    /// <summary>종료 주파수(Hz).</summary>
    public double EndFreq { get; set; }
    /// <summary>변조 방식 코드값.</summary>
    public int Modulation { get; set; }
    /// <summary>중심 주파수(Hz).</summary>
    public double CenterFreq { get; set; }
    /// <summary>대역폭(Hz).</summary>
    public double BandWidth { get; set; }
    /// <summary>세그먼트 스니펫 파일명.</summary>
    public string SnippetFileName { get; set; } = "";
    /// <summary>DB에 적재된 세그먼트 ID(이관 후 매핑 키).</summary>
    public long DBSegID { get; set; }
    /// <summary>패턴 매칭 값(식별 신뢰도/유사도 지표).</summary>
    public double PatternValue { get; set; }

    /// <summary>탐지 유형 표시 문자열. 코드값 1→AI, 2→TR, 그 외 원본 값.</summary>
    public string DetTypeText => DetectingType switch
    {
        1 => "AI",
        2 => "TR",
        _ => DetectingType.ToString()
    };
    /// <summary>시작 주파수 표시 문자열(소수 1자리).</summary>
    public string StartFreqText => $"{StartFreq:F1}";
    /// <summary>종료 주파수 표시 문자열(소수 1자리).</summary>
    public string EndFreqText   => $"{EndFreq:F1}";
    /// <summary>중심 주파수 표시 문자열(소수 1자리).</summary>
    public string CenterFreqText => $"{CenterFreq:F1}";
    /// <summary>대역폭 표시 문자열(소수 1자리).</summary>
    public string BandWidthText  => $"{BandWidth:F1}";
}
