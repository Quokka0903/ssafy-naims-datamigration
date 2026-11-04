namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>게이트 판정 항목 하나.</summary>
/// <param name="Name">지표 이름.</param>
/// <param name="Value">관측값(사람이 읽는 형태).</param>
/// <param name="Expected">합격 기준.</param>
/// <param name="Pass">통과 여부.</param>
/// <param name="Blocking">불합격 시 진행을 막는 항목인지(false 면 경고).</param>
/// <param name="Detail">근거·조치 안내.</param>
public sealed record GateCheck(
    string Name, string Value, string Expected, bool Pass, bool Blocking, string Detail = "")
{
    public string Icon => Pass ? "✓" : (Blocking ? "✗" : "⚠");
    public string Level => Pass ? "통과" : (Blocking ? "차단" : "경고");
}
