namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>TR 확정 결과(.tmp) 세그먼트의 후보 항목. C++ TR_RESULT_ITEM(52바이트).</summary>
public sealed class TrResultItem
{
    public int DbTrSegId { get; set; }
    public string SourceName { get; set; } = "";
    public byte Type { get; set; }
    public float Score { get; set; }
    public float MatchRate { get; set; }
    public int Rank { get; set; }
    public bool IsConfirmed { get; set; }
}
