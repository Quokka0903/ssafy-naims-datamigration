namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>AI 확정 결과 파일(ai_식별결과.tmp)의 이벤트. C++ AI_EVENT_RESULT.</summary>
public sealed class AiTmpEventResult
{
    public int EventId { get; set; }
    public string ConfirmedSonarName { get; set; } = "";
    public string ConfirmedPulseName { get; set; } = "";
    public string ConfirmedComment { get; set; } = "";
    public float ConfirmedScore { get; set; }
    /// <summary>확정 방식: 1 = 소나 확정, 2 = 펄스 확정, 3 = 식별 불가, 4 = 운용자 수동 확정. 1 · 2 일 때만 후보 하나가 기록된다</summary>
    public int ConfirmMode { get; set; }
    public int ConfirmedDbPulseId { get; set; }
    public List<AiTmpCandidate> Candidates { get; } = new();
}
