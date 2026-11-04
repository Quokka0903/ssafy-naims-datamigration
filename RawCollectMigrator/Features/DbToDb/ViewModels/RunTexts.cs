using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.ViewModels;

/// <summary>DryRun · Trial · Commit 실행의 화면 · 로그 문구.</summary>
/// <param name="LogTitle">로그 파일 첫 줄.</param>
/// <param name="Running">실행 중 상태줄.</param>
/// <param name="Done">완료 상태줄 머리.</param>
/// <param name="FileTag">보관 로그 파일 이름에 붙는 꼬리표.</param>
internal sealed record RunTexts(string LogTitle, string Running, string Done, string FileTag)
{
    private static readonly RunTexts DryRun = new("미리보기(DryRun)", "미리보기 실행 중…", "미리보기(계획)", "dryrun");
    private static readonly RunTexts Trial = new("시험 실행(Trial, 롤백)", "시험 실행 중 (롤백)…", "시험(롤백됨)", "trial");
    private static readonly RunTexts Commit = new("실제 이관(Commit)", "실제 이관 실행 중…", "이관 완료(커밋)", "commit");

    public static RunTexts Of(RunMode mode) => mode switch
    {
        RunMode.DryRun => DryRun,
        RunMode.Trial => Trial,
        _ => Commit,
    };
}
