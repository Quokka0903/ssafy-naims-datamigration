using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows.Input;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.ViewModels;

// [찾기:사후조회] [찾기:지난결과탭]
/// <summary>
/// 최상단 「지난 이관 결과」 탭. 세션 폴더(logs/session_*)를 최신 순으로 나열하고,
/// 고른 세션의 요약을 보여 준 뒤 결과 대조 창을 연다.
///
/// <para>2026-12-01 — 예전에는 DB→DB 화면의 버튼 하나(파일 고르기 창)였다. 그 화면이 너무 붐벼서
/// 사후 조회를 따로 떼어 냈다. 무엇을 되살리는지(06_mapping_records.json)는 <see cref="SessionResultLoader"/>
/// 와 <see cref="DbToDbViewModel.OpenPastSession"/> 한 곳 그대로다 — 이 탭은 고르기만 한다.</para>
/// </summary>
public sealed class PastResultsViewModel : ObservableObject
{
    private readonly Action<string> _openResult;
    private readonly IDialogService _dialogs;
    private PastSessionRow? _selected;
    private string _detail = "왼쪽에서 세션을 고르세요.";
    private string _status = "";

    /// <param name="openResult">세션 폴더로 결과 대조 창을 여는 함수(DB→DB 화면 것 — 지금 접속으로 대조한다).</param>
    /// <param name="dialogs">메시지 창구.</param>
    public PastResultsViewModel(Action<string> openResult, IDialogService dialogs)
    {
        _openResult = openResult;
        _dialogs = dialogs;
        RefreshCommand = new RelayCommand(Refresh);
        OpenResultCommand = new RelayCommand(OpenResult, () => Selected?.HasRecords == true);
        OpenFolderCommand = new RelayCommand(OpenFolder, () => Selected != null);
    }

    public ObservableCollection<PastSessionRow> Sessions { get; } = new();

    public PastSessionRow? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value)) return;
            Detail = value == null ? "왼쪽에서 세션을 고르세요." : BuildDetail(value);
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>고른 세션의 요약(00_summary.txt 와 승인 기록).</summary>
    public string Detail { get => _detail; private set => SetProperty(ref _detail, value); }

    public string Status { get => _status; private set => SetProperty(ref _status, value); }

    public ICommand RefreshCommand { get; }
    public ICommand OpenResultCommand { get; }
    public ICommand OpenFolderCommand { get; }

    /// <summary>세션 목록을 다시 읽는다(탭을 열 때마다 부른다 — 방금 끝난 세션도 보이게).</summary>
    public void Refresh()
    {
        var keep = Selected?.SessionId;
        Sessions.Clear();
        foreach (var s in SessionResultLoader.List(SessionResultLoader.DefaultLogsRoot))
            Sessions.Add(PastSessionRow.From(s));
        int committed = Sessions.Count(s => s.Committed);
        Status = $"세션 {Sessions.Count}개 · 커밋까지 간 세션 {committed}개 — 결과 대조는 커밋 세션만 열 수 있습니다(리허설만 한 세션은 대조할 짝이 없습니다).";
        Selected = Sessions.FirstOrDefault(s => s.SessionId == keep) ?? Sessions.FirstOrDefault();
    }

    private void OpenResult()
    {
        if (Selected is not { HasRecords: true } s) return;
        _openResult(s.Dir);
    }

    private void OpenFolder()
    {
        if (Selected is not { } s) return;
        try { System.Diagnostics.Process.Start("explorer.exe", s.Dir); }
        catch (Exception ex) { _dialogs.ShowWarning("폴더를 열지 못했습니다: " + ex.Message, "지난 이관 결과"); }
    }

    private static string BuildDetail(PastSessionRow s)
    {
        var lines = new List<string>
        {
            $"세션 {s.SessionId}   ·   {s.StatusText}",
            $"타겟  {s.Target}",
            $"소스  {s.Source}",
        };
        if (s.Approver.Length > 0) lines.Add($"승인  {s.Approver} · {s.GateText}");
        lines.Add("");

        var summary = Path.Combine(s.Dir, "00_summary.txt");
        if (File.Exists(summary))
        {
            try { lines.Add(File.ReadAllText(summary)); }
            catch (IOException ex) { lines.Add("(요약 파일을 읽지 못했습니다: " + ex.Message + ")"); }
        }
        else lines.Add("(요약 파일 없음 — 리허설이 중간에 멈췄거나 커밋 전 세션입니다)");
        return string.Join(Environment.NewLine, lines);
    }
}

/// <summary>「지난 이관 결과」 목록의 한 줄.</summary>
public sealed record PastSessionRow(
    string Dir, string SessionId, DateTime When, bool HasRecords, bool Committed,
    string Target, string Source, string Approver, string GateText)
{
    public string WhenText => When.ToString("yyyy-MM-dd HH:mm");
    public string StatusText => Committed ? "커밋 완료" : HasRecords ? "레코드 짝 있음" : "리허설만";

    /// <summary>세션 폴더의 기록 파일에서 한 줄을 만든다. 파일이 깨져도 줄은 만든다(빈 칸으로).</summary>
    public static PastSessionRow From(SessionResultLoader.SessionInfo s)
    {
        string target = "", source = "", approver = "", gate = "";
        try
        {
            var sess = Path.Combine(s.Dir, "00_session.json");
            if (File.Exists(sess))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(sess));
                target = Describe(doc.RootElement, "target");
                source = Describe(doc.RootElement, "source");
            }
            var appr = Path.Combine(s.Dir, "04_gate_approval.json");
            if (File.Exists(appr))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(appr));
                var r = doc.RootElement;
                approver = r.TryGetProperty("approver", out var a) ? a.GetString() ?? "" : "";
                bool passed = r.TryGetProperty("gatePassed", out var g) && g.ValueKind == JsonValueKind.True;
                gate = passed ? "게이트 통과 상태에서 승인" : "⚠ 게이트 차단 상태에서 승인";
            }
        }
        catch (Exception) { /* 목록은 기록이 깨져도 보여야 한다 */ }
        return new PastSessionRow(s.Dir, s.SessionId, s.When, s.HasRecords, s.Committed, target, source, approver, gate);
    }

    // 접속문자열은 상단 접속 바와 같은 규칙(AppSession.ServerOf)으로 "서버/DB" 만 보인다 — 비밀번호는 나오지 않는다.
    private static string Describe(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var e) || !e.TryGetProperty("conn", out var c)) return "";
        return AppSession.ServerOf(AppSession.StripPassword(c.GetString() ?? ""));
    }
}
