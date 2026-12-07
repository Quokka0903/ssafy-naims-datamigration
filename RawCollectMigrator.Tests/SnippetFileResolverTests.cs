using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 스니펫·영상 파일 탐색(FileIndex · SnippetFileResolver)의 계약. DB 행이 가리키는 파일을 못 찾으면 blob 이 빈 값이 되므로,
/// 「어느 파일을 집는가」와 「못 찾아도 죽지 않고 그 사실을 드러내는가」가 이관 완결성의 일부다.
/// 실제 임시 폴더로 시험한다(모의 객체 없음). 부분 실패 인덱스(접근 불가 하위 폴더)는 이 환경에서 만들 수 없어 다루지 않는다.
/// </summary>
public sealed class SnippetFileResolverTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rcm_snip_" + Guid.NewGuid().ToString("N"));

    public SnippetFileResolverTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* 시험 뒤 정리 실패는 무시 */ }
    }

    private string Dir(params string[] parts)
    {
        var p = Path.Combine(new[] { _root }.Concat(parts).ToArray());
        Directory.CreateDirectory(p);
        return p;
    }

    private static string Put(string dir, string name, int bytes = 4)
    {
        var p = Path.Combine(dir, name);
        File.WriteAllBytes(p, new byte[bytes]);
        return p;
    }

    // ── FileIndex ────────────────────────────────────────────────────

    [Fact]
    public void Index_finds_files_in_subfolders_and_ignores_case()
    {
        var deep = Put(Dir("SNIPPET", "2017"), "Frame_001.GRM");

        var idx = FileIndex.Build(_root);

        Assert.True(idx.RootExists);
        Assert.True(idx.TryGet("frame_001.grm", out var found));
        Assert.Equal(deep, found);
        Assert.Equal(1, idx.FileCount);
        Assert.False(idx.PartialFailure);
    }

    [Fact]
    public void Same_name_prefers_the_shallower_path()
    {
        var shallow = Put(Dir("A"), "x.grm");
        Put(Dir("A", "sub", "deeper"), "x.grm");

        Assert.True(FileIndex.Build(_root).TryGet("x.grm", out var found));
        Assert.Equal(shallow, found);
    }

    [Fact]
    public void Same_name_at_the_same_depth_is_decided_by_folder_name_order_not_enumeration_order()
    {
        // 열거 순서는 비보장이라 이름순으로 결정적으로 만든다 — 어느 폴더를 먼저 만들었는지와 무관해야 한다.
        var b = Put(Dir("b"), "x.grm");
        var a = Put(Dir("a"), "x.grm");

        Assert.True(FileIndex.Build(_root).TryGet("x.grm", out var found));
        Assert.Equal(a, found);
        Assert.NotEqual(b, found);
    }

    [Fact]
    public void Missing_root_does_not_throw_and_reports_that_it_is_missing()
    {
        var idx = FileIndex.Build(Path.Combine(_root, "없는폴더"));

        Assert.False(idx.RootExists);
        Assert.Equal(0, idx.FileCount);
        Assert.False(idx.TryGet("x.grm", out _));
    }

    [Fact]
    public void System_attribute_files_are_not_indexed()
    {
        var p = Put(Dir(), "desktop.ini");
        File.SetAttributes(p, File.GetAttributes(p) | FileAttributes.System);
        Put(Dir(), "keep.grm");

        var idx = FileIndex.Build(_root);

        Assert.False(idx.TryGet("desktop.ini", out _));
        Assert.True(idx.TryGet("keep.grm", out _));
    }

    [Fact]
    public void PathsExcept_lists_only_unreferenced_files_for_orphan_detection()
    {
        Put(Dir(), "used.grm");
        var orphan = Put(Dir("sub"), "orphan.grm");

        var orphans = FileIndex.Build(_root).PathsExcept(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "used.grm" });

        Assert.Equal(new[] { orphan }, orphans);
    }

    [Fact]
    public void Cancelling_stops_the_scan_instead_of_returning_a_partial_index()
    {
        Put(Dir(), "x.grm");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => FileIndex.Build(_root, cts.Token));
    }

    // ── SnippetFileResolver ──────────────────────────────────────────

    [Fact]
    public void Found_file_reports_path_size_and_source_label()
    {
        var p = Put(Dir("SNIPPET"), "a.grm", bytes: 123);
        var r = new SnippetFileResolver([new("SNIPPET", _root)]).Resolve("A.GRM");

        Assert.True(r.Found);
        Assert.Equal(p, r.FullPath);
        Assert.Equal(123, r.Size);
        Assert.Equal("SNIPPET", r.SourceLabel);
        Assert.False(r.IndexIncomplete);
    }

    [Fact]
    public void First_root_wins_and_later_roots_are_only_consulted_when_it_has_no_match()
    {
        var first = Dir("first"); var second = Dir("second");
        var inFirst = Put(first, "both.grm"); Put(second, "both.grm");
        var onlySecond = Put(second, "only2.grm");
        var resolver = new SnippetFileResolver([new("1순위", first), new("2순위", second)]);

        var both = resolver.Resolve("both.grm");
        var only2 = resolver.Resolve("only2.grm");

        Assert.Equal(inFirst, both.FullPath);
        Assert.Equal("1순위", both.SourceLabel);
        Assert.Equal(onlySecond, only2.FullPath);
        Assert.Equal("2순위", only2.SourceLabel);
    }

    [Fact]
    public void Not_found_returns_the_expected_first_root_path_for_diagnostics_without_throwing()
    {
        var resolver = new SnippetFileResolver([new("SNIPPET", _root)]);

        var r = resolver.Resolve("missing.grm");

        Assert.False(r.Found);
        Assert.Equal(Path.Combine(_root, "missing.grm"), r.FullPath);
        Assert.Equal(0, r.Size);
        Assert.Equal("", r.SourceLabel);
        Assert.False(r.IndexIncomplete);   // 인덱스가 온전하면 「없음」은 진짜 없음이다
    }

    [Fact]
    public void Unreachable_root_is_a_clean_not_found_and_is_logged()
    {
        var log = new List<string>();
        var missing = Path.Combine(_root, "unreachable");
        var resolver = new SnippetFileResolver([new("SNIPPET", missing)], log.Add);

        var r = resolver.Resolve("x.grm");

        Assert.False(r.Found);
        Assert.Contains(log, l => l.Contains("루트 접근 불가") && l.Contains(missing));
        Assert.Contains("접근 불가", resolver.DescribeLoaded());
    }

    [Fact]
    public void Blank_root_paths_are_dropped_and_no_roots_means_not_found()
    {
        var resolver = new SnippetFileResolver([new("빈", ""), new("공백", "   ")]);

        var r = resolver.Resolve("x.grm");

        Assert.Null(resolver.PrimaryRoot);
        Assert.False(r.Found);
        Assert.Equal("x.grm", r.FullPath);   // 기준 경로가 없으면 파일명 그대로
    }

    [Fact]
    public void Index_is_built_once_per_root_so_files_added_later_are_not_seen_by_the_same_resolver()
    {
        // 문서화된 동작(「인덱스는 루트별로 1회만 만들고 재사용한다」). 새 파일을 보려면 새 resolver 를 만든다.
        var resolver = new SnippetFileResolver([new("SNIPPET", _root)]);
        Assert.False(resolver.Resolve("late.grm").Found);

        Put(Dir(), "late.grm");

        Assert.False(resolver.Resolve("late.grm").Found);
        Assert.True(new SnippetFileResolver([new("SNIPPET", _root)]).Resolve("late.grm").Found);
    }

    [Fact]
    public void DescribeLoaded_is_empty_until_an_index_exists_then_lists_label_and_count()
    {
        Put(Dir(), "a.grm"); Put(Dir("s"), "b.grm");
        var resolver = new SnippetFileResolver([new("SNIPPET", _root)]);
        Assert.Equal("", resolver.DescribeLoaded());

        resolver.Resolve("a.grm");

        Assert.Equal("SNIPPET 2개", resolver.DescribeLoaded());
        Assert.False(resolver.AnyPartialIndex);
        Assert.Equal(_root, resolver.PrimaryRoot!.Path);
    }
}
