using System.IO;
using System.Text.Json;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 사후 증거 파일(소스PK→타겟RECORD_ID 매핑·빈 값 적재 목록). 「무엇이 무엇으로 옮겨졌는가」의 유일한 근거라
/// 신규/재사용 구분이 맞는지, TSV 열이 탭·개행으로 깨지지 않는지, 부재 0건이면 빈 파일을 만들지 않는지를 고정한다. 합성 값만 쓴다.
/// </summary>
public sealed class MappingExporterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "naims_mapexp_" + Guid.NewGuid().ToString("N"));
    public MappingExporterTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { /* 임시 폴더 */ } }

    private static MigrationReport Report()
    {
        var t = new TableResult { Source = "SYN\tTAB", Target = "STD_SYN", SourcePk = "SYN_ID", Inserted = 1, Reused = 1 };
        t.IdPairs.Add((10, 1001));
        t.IdPairs.Add((11, 1002));
        t.ReusedSourcePks.Add(11);
        var r = new MigrationReport();
        r.Tables.Add(t);
        return r;
    }

    [Fact]
    public void Record_map_labels_new_and_reused_rows_and_keeps_every_pair()
    {
        var files = MappingExporter.WriteRecordMap(Report(), _dir);
        var lines = File.ReadAllLines(files[0]).Skip(1).ToList();

        Assert.Equal(2, lines.Count);
        Assert.EndsWith("신규", lines[0]);
        Assert.Contains("\t10\t", lines[0]);
        Assert.Contains("\t1001\t", lines[0]);
        Assert.EndsWith("재사용", lines[1]);
    }

    [Fact]
    public void Tabs_inside_a_cell_do_not_shift_the_columns()
    {
        var files = MappingExporter.WriteRecordMap(Report(), _dir);
        foreach (var line in File.ReadAllLines(files[0]).Skip(1))
            Assert.Equal(6, line.Split('\t').Length);
    }

    [Fact]
    public void Record_map_json_counts_match_the_report()
    {
        var files = MappingExporter.WriteRecordMap(Report(), _dir);
        using var doc = JsonDocument.Parse(File.ReadAllText(files[1]));
        Assert.Equal(2, doc.RootElement.GetProperty("summary").GetProperty("pairs").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("summary").GetProperty("inserted").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("summary").GetProperty("reused").GetInt32());
        Assert.Equal(2, doc.RootElement.GetProperty("pairs").GetArrayLength());
    }

    [Fact]
    public void Missing_file_list_writes_nothing_when_no_file_was_missing()
    {
        Assert.Empty(MappingExporter.WriteMissingFileList(Report(), _dir));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Missing_file_list_names_each_row_that_was_loaded_empty()
    {
        var r = Report();
        r.Tables[0].MissingFileRefs.Add((10, "WAV", "a.wav"));
        r.Tables[0].MissingFileRefs.Add((10, "GRM", "a.grm"));
        r.Tables[0].MissingFileRefs.Add((11, "WAV", "b\tb.wav"));

        var files = MappingExporter.WriteMissingFileList(r, _dir);
        Assert.Equal(2, files.Count);
        Assert.Equal(3, File.ReadAllLines(files[0]).Skip(1).Count());
        using var doc = JsonDocument.Parse(File.ReadAllText(files[1]));
        Assert.Equal(3, doc.RootElement.GetProperty("summary").GetProperty("refs").GetInt32());
        Assert.Equal(2, doc.RootElement.GetProperty("summary").GetProperty("rows").GetInt32());   // 행 기준: (표,PK) 중복 제거
    }
}
