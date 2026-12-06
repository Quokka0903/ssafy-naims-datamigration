using System.IO;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 덤프 복구의 파괴적 단계(DROP/TRUNCATE) 보호와 순수 보조 함수. 보호 스키마 검사가 입력 문자열 그대로만 비교하면
/// 따옴표 등으로 우회된 이름이 정리 단계에서 정화돼 SYSTEM 스키마의 테이블을 지울 수 있다(실제로 그랬다).
/// 파일은 임시 폴더의 합성 바이트만 쓴다.
/// </summary>
public sealed class DumpRestoreSafetyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "naims_dump_" + Guid.NewGuid().ToString("N"));
    public DumpRestoreSafetyTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { /* 임시 폴더 */ } }

    [Theory]
    [InlineData("SYSTEM")]
    [InlineData("system")]
    [InlineData("  System  ")]
    [InlineData("\"SYSTEM\"")]          // 따옴표로 우회
    [InlineData("SYS-TEM")]              // 정화되면 SYSTEM
    [InlineData("SYSTEM;")]
    [InlineData("SYS TEM")]
    [InlineData("sys")]
    [InlineData("PUBLIC")]
    [InlineData("XDB")]
    public void Protected_schemas_are_recognised_even_when_the_input_is_dressed_up(string raw)
    {
        Assert.True(DumpRestore.IsProtectedSchema(raw), raw);
    }

    [Theory]
    [InlineData("LEGACYNAIMS")]
    [InlineData("NAIMS")]
    [InlineData("REH")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Dedicated_or_empty_schemas_are_not_flagged_as_protected(string? raw)
    {
        Assert.False(DumpRestore.IsProtectedSchema(raw), raw);
    }

    [Fact]
    public async Task Clean_refuses_a_protected_schema_before_any_connection_is_attempted()
    {
        // 정리 모드를 켠 복구가 보호 스키마를 대상으로 오면 접속도 하기 전에 거부하고 false 다(DBA 접속 문자열은 쓰이지 않는다).
        var dump = Path.Combine(_dir, "a.dmp");
        File.WriteAllBytes(dump, new byte[16]);
        var log = new List<string>();
        var ok = await DumpRestore.RunAsync(new DumpRestoreOptions
        {
            DumpPath = dump, DbaConnect = "u/p@invalid.example:1/x", TargetSchema = "\"SYSTEM\"",
            ForcedKind = OracleDumpKind.DataPump, CleanMode = RestoreCleanMode.DropTargetTables,
        }, log.Add, CancellationToken.None);

        Assert.False(ok);
        // ORACLE_HOME 이 없는 PC 에서는 그 앞에서 멈춘다 — 어느 쪽이든 정리에 닿지 않았음을 보인다.
        Assert.DoesNotContain(log, l => l.Contains("선정리(DROP)"));
    }

    [Fact]
    public void Classic_export_header_is_detected_and_anything_else_is_data_pump()
    {
        var classic = Path.Combine(_dir, "c.dmp");
        File.WriteAllBytes(classic, [0x03, 0x00, .. System.Text.Encoding.ASCII.GetBytes("IEXPORT:V10.02.01\nUSYSTEM")]);
        var pump = Path.Combine(_dir, "p.dmp");
        File.WriteAllBytes(pump, new byte[] { 0x00, 0x00, 0x00, 0x01, 0xFF, 0xFE, 0x10, 0x20 });
        var empty = Path.Combine(_dir, "e.dmp");
        File.WriteAllBytes(empty, []);

        Assert.Equal(OracleDumpKind.ClassicExp, DumpRestore.DetectKind(classic));
        Assert.Equal(OracleDumpKind.DataPump, DumpRestore.DetectKind(pump));
        Assert.Equal(OracleDumpKind.Unknown, DumpRestore.DetectKind(empty));
        Assert.Equal(OracleDumpKind.Unknown, DumpRestore.DetectKind(Path.Combine(_dir, "none.dmp")));
    }

    [Fact]
    public void Dump_folder_resolves_to_dmp_files_in_name_order_ignoring_other_files()
    {
        foreach (var n in new[] { "b.DMP", "a.dmp", "c.txt", "d.dmp.bak" }) File.WriteAllBytes(Path.Combine(_dir, n), [1]);
        var names = DumpRestore.ResolveDumpFiles(_dir).Select(Path.GetFileName).ToList();

        Assert.Equal(2, names.Count);
        Assert.Equal("a.dmp", names[0]);
        Assert.Equal("b.DMP", names[1]);
    }

    [Fact]
    public void Single_file_resolves_to_itself_and_missing_or_blank_paths_to_nothing()
    {
        var f = Path.Combine(_dir, "x.dmp");
        File.WriteAllBytes(f, [1]);
        Assert.Equal(f, Assert.Single(DumpRestore.ResolveDumpFiles(f)));
        Assert.Empty(DumpRestore.ResolveDumpFiles(Path.Combine(_dir, "nope.dmp")));
        Assert.Empty(DumpRestore.ResolveDumpFiles(""));
    }
}
