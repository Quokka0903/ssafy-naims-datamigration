using System.IO;
using System.Text.Json;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;
using Xunit.Abstractions;

namespace RawCollectMigrator.Tests;

// [찾기:리그세션]
/// <summary>
/// 리그 통합 — 운영자가 화면에서 거치는 <b>세션 전체</b>(연결 점검 G1 → 매핑 G2 → DryRun G3 → Trial·G4 채점 → 승인 → Commit →
/// 사후 검증)를 <see cref="MigrationSession"/> 으로 그대로 돌린다. 지금까지 리그는 실행기(<see cref="DbToDbExecutor"/>)만 돌려
/// 게이트 채점·소스 지문·사후 검증·산출물 기록은 단위시험과 코드 읽기로만 확인됐다.
///
/// 쓰기를 하므로 커밋 리그와 <b>같은 스위치·같은 가드</b>를 쓴다(<c>NAIMS_RIG=1</c> + <c>NAIMS_RIG_COMMIT=1</c>, localhost 의
/// <c>NAIMS2_MigTest_*</c>/<c>MigVerify_*</c> 만). 승인 단계는 사람이 하는 일이므로 시험은 「G4 가 통과일 때만」 승인한다 —
/// 차단이면 커밋하지 않고 그 사실을 수치로 남긴다(차단 자체가 운영자가 보게 될 결과다).
/// </summary>
public class MigrationSessionRigTests
{
    private readonly ITestOutputHelper _out;
    public MigrationSessionRigTests(ITestOutputHelper output) => _out = output;

    private static string? SrcConn => Environment.GetEnvironmentVariable("NAIMS_TEST_SRC_CONN");
    private static string? DstConn => Environment.GetEnvironmentVariable("NAIMS_TEST_DST_CONN");

    private static IReadOnlyDictionary<string, FrameDuplicateDecision> FrameDecisions()
    {
        var path = Environment.GetEnvironmentVariable("NAIMS_TEST_FRAME_DECISIONS");
        return string.IsNullOrWhiteSpace(path) ? new Dictionary<string, FrameDuplicateDecision>()
            : JsonSerializer.Deserialize<Dictionary<string, FrameDuplicateDecision>>(File.ReadAllText(path))
              ?? new Dictionary<string, FrameDuplicateDecision>();
    }

    /// <summary>
    /// 스니펫 파일 루트. 현장 공유 경로는 이 PC 에서 닿지 않아 G1 의 「파일 루트 접근」이 차단된다 — 그것은 환경의 사실이지
    /// 게이트 흐름의 결함이 아니다. 그래서 <c>NAIMS_TEST_SNIPPET_ROOT</c> 가 있으면 그것을, 없으면 <b>빈 폴더</b>를 루트로 준다
    /// (접근은 되지만 파일은 없다 → blob 은 빈 값으로 적재되고 「파일 확보율」 경고가 뜬다. 커밋 리그와 같은 상황).
    /// </summary>
    private static string SnippetRoot()
    {
        var env = Environment.GetEnvironmentVariable("NAIMS_TEST_SNIPPET_ROOT");
        if (!string.IsNullOrWhiteSpace(env)) return env;
        var dir = Path.Combine(Environment.GetEnvironmentVariable("NAIMS_TEST_LOG_DIR") ?? Path.GetTempPath(), "empty_snippet_root");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [SkippableFact]
    public async Task Rig_Session_RehearsalThenApprovedCommitThenVerify()
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("NAIMS_RIG") == "1"
                   && Environment.GetEnvironmentVariable("NAIMS_RIG_COMMIT") == "1",
                   "NAIMS_RIG=1 과 NAIMS_RIG_COMMIT=1 이 둘 다 필요 — 세션 리그는 커밋을 하므로 opt-in.");
        Skip.If(string.IsNullOrEmpty(SrcConn), "NAIMS_TEST_SRC_CONN 미설정");
        var refuse = DbToDbRigCommitTests.RefuseReason(DstConn);
        Skip.If(refuse != null, "쓰기 차단 — " + refuse);

        await CryptoContext.DiscoverOracleCryptoAsync(SrcConn!, DbConnectionMode.Odbc, _ => { });

        var opt = new DbToDbOptions
        {
            SourceKind = DbProviderKind.Oracle,
            SourceMode = DbConnectionMode.Odbc,
            SourceConnStr = SrcConn!,
            TargetConnStr = DstConn!,
            Mode = RunMode.Commit,
            MaxRowsPerTable = 0,
            UseDecryption = true,
            FrameDuplicateDecisions = FrameDecisions(),
            ClassificationRoot = SnippetRoot(),
        };
        var session = new MigrationSession(opt, new SessionOptions { VerifyIdempotencyByRerun = true }, _ => { });

        bool passed = await session.RunRehearsalAsync();

        foreach (var g in new[] { session.G1, session.G2, session.G3, session.G4 })
            if (g != null) _out.WriteLine(g.ToText());
        _out.WriteLine($"리허설 완료={session.RehearsalComplete} · G4 통과={passed} · 세션 폴더={session.Dir}");

        Assert.True(session.RehearsalComplete, "리허설이 G4 채점까지 가지 못했다(G1~G3 에서 차단) — 위 게이트 출력을 본다.");
        Assert.NotNull(session.Fingerprint);
        Assert.NotNull(session.TrialReport);

        if (!passed)
        {
            // 운영자가 [실제 이관] 을 누를 수 없는 상태다. 커밋하지 않고, 차단 항목을 그대로 보여 준다.
            foreach (var c in session.G4!.Checks.Where(c => !c.Pass && c.Blocking))
                _out.WriteLine($"  차단 항목: {c.Name} = {c.Value} (기준 {c.Expected}) {c.Detail}");
            Assert.Fail("G4 가 차단이라 승인·커밋하지 않았다 — 위 차단 항목이 운영자가 보게 될 이유다.");
        }

        bool committed = await session.RunCommitAsync("rig-session");
        Assert.True(committed, "승인 후 커밋 단계가 중단됐다(소스 지문 불일치 등).");

        var verifyPath = Path.Combine(session.Dir, "06_verify.json");
        Assert.True(File.Exists(verifyPath), "사후 검증 산출물(06_verify.json)이 없다.");
        var verifyText = File.ReadAllText(verifyPath);
        _out.WriteLine("사후 검증 산출물:" + Environment.NewLine + verifyText);
        using var doc = JsonDocument.Parse(verifyText);
        var problems = doc.RootElement.GetProperty("Problems");
        Assert.True(problems.GetArrayLength() == 0, "사후 검증 문제 " + problems.GetArrayLength() + "건 — 위 산출물을 본다.");
        Assert.True(File.Exists(Path.Combine(session.Dir, "00_summary.txt")), "최종 요약(00_summary.txt)이 없다.");
    }
}
