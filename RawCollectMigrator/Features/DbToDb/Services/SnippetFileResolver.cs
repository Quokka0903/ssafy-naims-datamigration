using System.IO;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 스니펫/영상 파일을 지정된 폴더에서 찾는다.
///
/// [NAIMS-ISSUE:SNIPPET-ROOTS] 파일 출처는 CLASSIFICATIONDB 한 곳으로 고정한다 (2026-08-18 변경).
///   \...\MSU\CLASSIFICATIONDB\{SNIPPET | IMAGE | CTRYIMAGE}
/// 예전에는 단주기·협대역 원음 폴더까지 2·3순위로 폴백 탐색했는데,
///   · 같은 파일명이 원음 폴더에도 있어 엉뚱한 파일을 집을 수 있고
///   · 적재된 blob 이 "어느 폴더에서 왔는지" 사후에 알 수 없어
/// 단일 루트로 좁혔다. 구조상 여러 루트를 받을 수 있게 두었으나(진단·이행 목적),
/// 운영 경로는 항상 원소 1개다.
///
/// 인덱스는 루트별로 1회만 만들고 재사용한다.
/// 부분 실패한 인덱스(SMB 일시 장애 등)는 영구 캐시하지 않고 쿨다운 후 재구축을 시도한다.
///
/// ⚠ 단일 스레드 전제: _cache 는 잠금 없이 쓴다. 실행기(행 순차 처리)·프리플라이트·
///   파일대조(UI 의 Task.Run 1개) 모두 한 번에 한 스레드에서만 호출한다.
///   병렬 호출로 바꾸려면 이 캐시부터 재설계해야 한다.
/// </summary>
public sealed class SnippetFileResolver
{
    public sealed record RootSpec(string Label, string Path);

    /// <summary>부분 실패 인덱스 재시도 쿨다운 — 대형 폴더의 지나친 전체 재열거를 막는다.</summary>
    private static readonly TimeSpan PartialRetryCooldown = TimeSpan.FromSeconds(60);

    private readonly List<RootSpec> _roots;
    private readonly Dictionary<string, FileIndex> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<string> _log;

    public SnippetFileResolver(IEnumerable<RootSpec> roots, Action<string>? log = null)
    {
        _roots = roots.Where(r => !string.IsNullOrWhiteSpace(r.Path)).ToList();
        _log = log ?? (_ => { });
    }

    /// <summary>
    /// 탐색 결과. IndexIncomplete 는 못 찾았을 때(Found=false) 탐색한 인덱스 중
    /// 부분 실패가 있으면 true — 파일이 실제로는 존재하는데 인덱스에 못 들어갔을 수 있다는 뜻.
    /// </summary>
    public sealed record Resolved(bool Found, string FullPath, long Size, string SourceLabel,
        bool IndexIncomplete = false);

    /// <summary>
    /// 우선순위 순서대로 파일을 찾는다. 앞 순위에서 찾으면 뒤 순위 인덱스는 만들지 않는다.
    /// </summary>
    public Resolved Resolve(string fileName, CancellationToken ct = default)
    {
        bool anyPartial = false;
        foreach (var r in _roots)
        {
            var idx = GetIndex(r.Path, ct);
            anyPartial |= idx.PartialFailure;
            if (idx.TryGet(fileName, out var path))
            {
                long size = 0;
                try { size = new FileInfo(path).Length; } catch { }
                return new Resolved(true, path, size, r.Label);
            }
        }

        // 못 찾음 — 1순위 기준 경로를 참고용으로 돌려준다.
        var first = _roots.FirstOrDefault();
        var guess = first == null ? fileName : Path.Combine(first.Path, fileName);
        return new Resolved(false, guess, 0, "", anyPartial);
    }

    public FileIndex GetIndex(string root, CancellationToken ct = default)
    {
        if (_cache.TryGetValue(root, out var idx))
        {
            // 온전한 인덱스는 그대로 재사용. 부분 실패 인덱스는 영구 캐시하지 않고
            // 쿨다운이 지나면 재구축을 시도한다 — SMB 일시 장애로 만들어진
            // "가짜 없음" 판정이 실행 내내 굳는 것을 막는다.
            if (!idx.PartialFailure || DateTime.UtcNow - idx.BuiltAtUtc < PartialRetryCooldown)
                return idx;
            _log($"[파일인덱스] 부분 인덱스 재구축 시도: {root}");
        }

        idx = FileIndex.Build(root, ct);
        if (idx.PartialFailure)
            _log($"[파일인덱스] ⚠ 부분 인덱스: {root} — {idx.FailureSummary}"
                 + " (인덱스에 없는 파일이 실제로는 존재할 수 있음)");
        else if (!idx.RootExists)
            _log($"[파일인덱스] 루트 접근 불가: {root}");
        _cache[root] = idx;
        return idx;
    }

    /// <summary>구축된 인덱스 중 부분 실패가 하나라도 있는지 (진단용).</summary>
    public bool AnyPartialIndex => _cache.Values.Any(i => i.PartialFailure);

    /// <summary>이미 구축된 인덱스들의 요약 (진단 표시용). 부분 실패도 침묵하지 않고 드러낸다.</summary>
    public string DescribeLoaded()
    {
        if (_cache.Count == 0) return "";
        var parts = _roots
            .Where(r => _cache.ContainsKey(r.Path))
            .Select(r =>
            {
                var i = _cache[r.Path];
                if (!i.RootExists) return $"{r.Label} (접근 불가)";
                return i.PartialFailure
                    ? $"{r.Label} {i.FileCount}개 ⚠부분({i.FailureSummary})"
                    : $"{r.Label} {i.FileCount}개";
            });
        return string.Join(" · ", parts);
    }

    /// <summary>1순위 루트(고아 파일 판정 기준).</summary>
    public RootSpec? PrimaryRoot => _roots.FirstOrDefault();
}
