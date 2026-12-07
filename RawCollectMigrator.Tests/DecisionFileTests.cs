using System.IO;
using System.Text.Json;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 사람이 한 판단을 담은 결정 파일. 깨진 파일을 조용히 빈 결정으로 읽고 다음 저장이 덮어써 복구 단서까지 없애던 것,
/// 쓰다가 죽으면 반쪽이 되던 것을 막는다.
/// </summary>
public sealed class DecisionFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "naims_decfile_" + Guid.NewGuid().ToString("N"));
    private string P(string name) => Path.Combine(_dir, name);
    public DecisionFileTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { /* 임시 폴더 */ } }

    [Fact]
    public void Missing_file_reads_as_empty_without_creating_anything()
    {
        var r = DecisionFile.Read<long>(P("none.json"), StringComparer.OrdinalIgnoreCase);
        Assert.Empty(r);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Valid_file_reads_with_the_requested_case_rule()
    {
        File.WriteAllText(P("fk.json"), "{\"Key\": 7}");
        var r = DecisionFile.Read<long>(P("fk.json"), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(7, r["KEY"]);
    }

    [Fact]
    public void Corrupt_json_is_moved_aside_not_deleted_and_not_left_to_be_overwritten()
    {
        File.WriteAllText(P("fk.json"), "{\"Key\": 7, \"Oth");   // 쓰다 만 파일
        var r = DecisionFile.Read<long>(P("fk.json"), StringComparer.OrdinalIgnoreCase);

        Assert.Empty(r);
        Assert.False(File.Exists(P("fk.json")));
        var broken = Directory.GetFiles(_dir, "fk.json.broken_*");
        Assert.Single(broken);
        Assert.Contains("\"Oth", File.ReadAllText(broken[0]));       // 원문이 그대로 남아 있다
    }

    [Fact]
    public void A_save_after_a_corrupt_read_does_not_destroy_the_broken_original()
    {
        File.WriteAllText(P("fk.json"), "not json");
        DecisionFile.Read<long>(P("fk.json"), StringComparer.OrdinalIgnoreCase);
        DecisionFile.WriteAtomic(P("fk.json"), JsonSerializer.Serialize(new Dictionary<string, long> { ["A"] = 1 }));

        Assert.Single(Directory.GetFiles(_dir, "fk.json.broken_*"));
        Assert.Equal(1, DecisionFile.Read<long>(P("fk.json"), StringComparer.OrdinalIgnoreCase)["A"]);
    }

    [Fact]
    public void Atomic_write_replaces_the_file_and_leaves_no_temp_file()
    {
        DecisionFile.WriteAtomic(P("a.json"), "{\"A\":1}");
        DecisionFile.WriteAtomic(P("a.json"), "{\"A\":2}");

        Assert.Equal(2, DecisionFile.Read<long>(P("a.json"), StringComparer.Ordinal)["A"]);
        Assert.Equal(new[] { P("a.json") }, Directory.GetFiles(_dir));
    }

    [Fact]
    public void Atomic_write_creates_the_missing_folder()
    {
        var path = Path.Combine(_dir, "sub", "deeper", "a.json");
        DecisionFile.WriteAtomic(path, "{}");
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Locked_file_is_read_as_empty_and_left_in_place()
    {
        File.WriteAllText(P("fk.json"), "{\"A\":1}");
        using var hold = new FileStream(P("fk.json"), FileMode.Open, FileAccess.Read, FileShare.None);
        var r = DecisionFile.Read<long>(P("fk.json"), StringComparer.Ordinal);
        Assert.Empty(r);
        Assert.Empty(Directory.GetFiles(_dir, "*.broken_*"));
    }

    [Fact]
    public void Strict_read_of_a_locked_file_throws_so_a_save_cannot_overwrite_decisions_it_could_not_see()
    {
        File.WriteAllText(P("fk.json"), "{\"A\":1}");
        using var hold = new FileStream(P("fk.json"), FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.ThrowsAny<IOException>(() => DecisionFile.Read<long>(P("fk.json"), StringComparer.Ordinal, strict: true));
    }

    [Fact]
    public void Strict_read_still_quarantines_a_corrupt_file_and_returns_empty()
    {
        File.WriteAllText(P("fk.json"), "{{{");
        Assert.Empty(DecisionFile.Read<long>(P("fk.json"), StringComparer.Ordinal, strict: true));
        Assert.Single(Directory.GetFiles(_dir, "fk.json.broken_*"));
    }

    [Fact]
    public void Frame_decision_store_goes_through_the_same_quarantine()
    {
        File.WriteAllText(P("frame.json"), "[[[");
        var r = FrameDuplicateStore.Load(P("frame.json"));
        Assert.Empty(r);
        Assert.Single(Directory.GetFiles(_dir, "frame.json.broken_*"));
    }
}
