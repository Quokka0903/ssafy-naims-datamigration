using System.IO;
using RawCollectMigrator.Features.Collection.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 수집원음자료 루트 스캔. 폴더명 규약(협대역/Signal_*.wav · 보조정보.alg)이 어긋나면 <b>0건</b>으로 조용히 끝나므로(NB-FOLDER-CONVENTION)
/// 규약에 맞는 것과 아닌 것을 가르는 현재 동작을 고정한다. 합성 폴더만 쓴다.
/// </summary>
public sealed class CollectionScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "naims_scan_" + Guid.NewGuid().ToString("N"));
    public CollectionScannerTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch { /* 임시 폴더 */ } }

    private static readonly string[] ExpectedWavs = ["Signal_001.wav", "Signal_002.wav"];
    private static readonly string[] ExpectedMissions = ["A_mission", "B_mission"];

    private string Mission(string name, string[]? wavs = null, bool alg = false, string nbFolder = "협대역", int wavBytes = 10)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);
        if (alg) File.WriteAllText(Path.Combine(dir, "보조정보.alg"), "x");
        if (wavs != null)
        {
            var nb = Path.Combine(dir, nbFolder);
            Directory.CreateDirectory(nb);
            foreach (var w in wavs) File.WriteAllBytes(Path.Combine(nb, w), new byte[wavBytes]);
        }
        return dir;
    }

    [Fact]
    public void Missing_root_gives_an_empty_list_not_an_exception()
    {
        Assert.Empty(CollectionScanner.Scan(Path.Combine(_root, "없는폴더")));
    }

    [Fact]
    public void Mission_with_signal_wavs_is_selectable_and_counts_only_Signal_pattern_files()
    {
        Mission("M1", ["Signal_001.wav", "Signal_002.wav", "other.wav", "Signal_003.txt"], alg: true);
        var row = Assert.Single(CollectionScanner.Scan(_root));

        Assert.Equal("M1", row.MissionName);
        Assert.Equal(2, row.WavCount);
        Assert.True(row.HasSupplementAlg);
        Assert.True(row.HasNbFolder);
        Assert.True(row.CanBeSelected);
        Assert.True(row.IsSelected);   // WAV 가 있으면 처음부터 선택
        Assert.Equal(ExpectedWavs, row.WavFiles.Select(Path.GetFileName));
    }

    [Fact]
    public void Mission_without_wavs_is_not_selectable_and_marked_as_no_target()
    {
        Mission("M2", wavs: null, alg: true);
        var row = Assert.Single(CollectionScanner.Scan(_root));

        Assert.Equal(0, row.WavCount);
        Assert.False(row.HasNbFolder);
        Assert.False(row.CanBeSelected);
        Assert.False(row.IsSelected);
        Assert.Equal("대상 없음", row.Status);
        row.IsSelected = true;          // 사용자가 강제로 켜도
        Assert.False(row.IsSelected);   // 대상이 없으면 켜지지 않는다
    }

    [Fact]
    public void Wrong_narrowband_folder_name_yields_zero_wavs_instead_of_guessing()
    {
        Mission("M3", ["Signal_001.wav"], nbFolder: "NB");   // 규약은 「협대역」
        var row = Assert.Single(CollectionScanner.Scan(_root));
        Assert.False(row.HasNbFolder);
        Assert.Equal(0, row.WavCount);
    }

    [Fact]
    public void Wavs_in_a_subfolder_of_the_narrowband_folder_are_not_counted()
    {
        var dir = Mission("M4", ["Signal_001.wav"]);
        var sub = Path.Combine(dir, "협대역", "하위");
        Directory.CreateDirectory(sub);
        File.WriteAllBytes(Path.Combine(sub, "Signal_999.wav"), new byte[3]);
        Assert.Equal(1, Assert.Single(CollectionScanner.Scan(_root)).WavCount);
    }

    [Fact]
    public void Rows_are_ordered_by_mission_name_and_total_size_covers_the_whole_mission_folder()
    {
        Mission("B_mission", ["Signal_1.wav"], alg: true, wavBytes: 100);
        Mission("A_mission", ["Signal_1.wav"], wavBytes: 50);
        var rows = CollectionScanner.Scan(_root);

        Assert.Equal(ExpectedMissions, rows.Select(r => r.MissionName));
        Assert.Equal(50, rows[0].TotalSizeBytes);
        Assert.Equal(101, rows[1].TotalSizeBytes);   // wav 100 + 보조정보.alg 1
    }

    [Fact]
    public void Loose_files_in_the_root_are_not_missions()
    {
        File.WriteAllText(Path.Combine(_root, "readme.txt"), "x");
        Assert.Empty(CollectionScanner.Scan(_root));
    }
}
