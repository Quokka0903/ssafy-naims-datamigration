using System.IO;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 한 폴더의 "파일명 → 전체경로" 인덱스.
/// SMB 공유에서 파일 하나마다 재귀 탐색하면 매우 느리므로, 폴더당 1회만 훑어 캐시한다.
/// 같은 이름이 여러 곳에 있으면 얕은 경로를 우선한다 — BFS(레벨 순회) + 레벨 내 이름순 정렬로
/// 명시적으로 보장한다(Directory.EnumerateFiles 의 열거 순서는 비보장).
///
/// ⚠ 단일 스레드 전제: 인스턴스는 불변이지만, 이를 캐시하는 SnippetFileResolver 와 함께
///   "한 번에 한 스레드"에서만 쓰는 것을 전제로 한다(실행기·프리플라이트·파일대조 모두 순차 사용).
/// </summary>
public sealed class FileIndex
{
    /// <summary>실패 사유 상세 보존 상한(그 이상은 개수만 센다).</summary>
    private const int MaxFailureDetail = 8;

    public string Root { get; }
    public int FileCount => _byName.Count;
    public bool RootExists { get; }

    /// <summary>
    /// 열거 중 일부 폴더를 읽지 못했으면 true.
    /// 이때 "인덱스에 없음"은 "파일이 없음"을 뜻하지 않는다(실제로는 존재할 수 있음).
    /// </summary>
    public bool PartialFailure => FailedDirCount > 0;

    /// <summary>열거에 실패한 폴더 수.</summary>
    public int FailedDirCount { get; }

    /// <summary>실패 사유(폴더별, 최대 <see cref="MaxFailureDetail"/>건 보존).</summary>
    public IReadOnlyList<string> FailureReasons => _failures;

    /// <summary>인덱스 구축 시각(UTC) — 부분 실패 인덱스의 재시도 쿨다운 판정용.</summary>
    public DateTime BuiltAtUtc { get; }

    /// <summary>부분 실패 요약 문구 (진단·로그용). 실패가 없으면 빈 문자열.</summary>
    public string FailureSummary => !PartialFailure
        ? ""
        : $"폴더 {FailedDirCount}개 열거 실패 (첫 사유: {_failures.FirstOrDefault() ?? "?"})";

    private readonly Dictionary<string, string> _byName;
    private readonly List<string> _failures;

    private FileIndex(string root, bool exists, Dictionary<string, string> map,
        List<string> failures, int failedDirCount)
    {
        Root = root;
        RootExists = exists;
        _byName = map;
        _failures = failures;
        FailedDirCount = failedDirCount;
        BuiltAtUtc = DateTime.UtcNow;
    }

    public static FileIndex Build(string root, CancellationToken ct = default)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var failures = new List<string>();
        int failedDirs = 0;

        // Directory.Exists 는 네트워크 오류 시 예외 없이 false 를 돌려준다.
        bool exists = Directory.Exists(root);
        if (exists)
        {
            // BFS 수동 재귀: 레벨 순회라 "얕은 경로 우선"이 구조적으로 보장되고,
            // 접근 불가 하위 폴더는 그 폴더만 건너뛰되 실패 사실을 기록한다.
            // (기존 Directory.EnumerateFiles(RecurseSubdirectories) 방식은 중간 예외 시
            //  전체 열거가 끊겨 "부분 인덱스"가 조용히 만들어졌고 — SMB 일시 장애 때
            //  존재하는 파일이 '없음'으로 오판되어 이관이 침묵 누락됐다.)
            var queue = new Queue<DirectoryInfo>();
            queue.Enqueue(new DirectoryInfo(root));
            while (queue.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var dir = queue.Dequeue();

                FileSystemInfo[] entries;
                try
                {
                    // 폴더당 1회 왕복으로 파일+하위폴더를 함께 얻는다(SMB 왕복 최소화).
                    // 속성은 열거 결과에 이미 실려 와 추가 왕복이 없다.
                    entries = dir.GetFileSystemInfos();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failedDirs++;
                    if (failures.Count < MaxFailureDetail)
                        failures.Add($"{dir.FullName}: {ex.Message}");
                    continue;
                }

                // 레벨 내에서도 이름순 정렬 — 어떤 동명 파일이 이기는지 결정적으로 만든다.
                Array.Sort(entries, static (a, b) =>
                    StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));

                foreach (var e in entries)
                {
                    // 기존 AttributesToSkip = FileAttributes.System 유지
                    if ((e.Attributes & FileAttributes.System) != 0) continue;
                    if (e is DirectoryInfo sub) queue.Enqueue(sub);
                    else if (!map.ContainsKey(e.Name)) map[e.Name] = e.FullName;
                }
            }
        }

        return new FileIndex(root, exists, map, failures, failedDirs);
    }

    public bool TryGet(string fileName, out string fullPath) => _byName.TryGetValue(fileName, out fullPath!);

    /// <summary>인덱스에 있으나 참조되지 않은 파일(고아) 열거.</summary>
    public IEnumerable<string> PathsExcept(HashSet<string> referencedNames)
        => _byName.Where(kv => !referencedNames.Contains(kv.Key)).Select(kv => kv.Value);
}
