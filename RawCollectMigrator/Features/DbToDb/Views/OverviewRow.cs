using System.ComponentModel;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Views;

// [찾기:이관결과창] 전체 요약 표의 한 행
/// <summary>
/// 테이블 하나가 "몇 건이 어떻게 옮겨졌는지" 한 줄 요약.
/// 검산식은 <c>소스 = 적재 + 재사용 + 건너뜀</c> 이다 — 멱등 재실행에서는 단순
/// 소스/타겟 행수 비교보다 이 식이 정확하다(재사용 분이 타겟에 새로 늘지 않기 때문).
/// </summary>
public sealed class OverviewRow : INotifyPropertyChanged
{
    private readonly TableResult _r;

    public OverviewRow(TableResult r) => _r = r;

    public string Source     => _r.Source;
    public string Target     => _r.Target;
    public int    SourceRows => _r.SourceRows;
    public int    Inserted   => _r.Inserted;
    public int    Reused     => _r.Reused;
    public int    Skipped    => _r.Skipped;
    public int    Derived    => _r.DerivedChildren;
    public int    Errors     => _r.Errors.Count;

    private long? _targetNow;
    public string TargetNow => _targetNow?.ToString("N0") ?? "-";

    /// <summary>이관 후 타겟 실제 행수를 채운다(비동기 조회 결과).</summary>
    public void SetTargetNow(long? n)
    {
        _targetNow = n;
        OnChanged(nameof(TargetNow));
    }

    private int Handled => _r.Inserted + _r.Reused + _r.Skipped;

    /// <summary>행 색 트리거용 키.</summary>
    public string StateKey =>
        _r.Blocked                 ? "Blocked" :
        _r.Errors.Count > 0        ? "Error"   :
        _r.SourceRows != Handled   ? "Mismatch" : "Ok";

    public string StateText => StateKey switch
    {
        "Blocked"  => "⛔ 차단",
        "Error"    => "⚠ 오류",
        "Mismatch" => "△ 불일치",
        _          => "✅ 일치",
    };

    public string CheckText => _r.Blocked
        ? "차단됨 — " + (_r.Errors.FirstOrDefault() ?? "")
        : _r.SourceRows == Handled
            ? "소스 = 적재+재사용+건너뜀"
            : $"소스 {_r.SourceRows:N0} ≠ 처리 {Handled:N0} (차이 {_r.SourceRows - Handled:N0})";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
