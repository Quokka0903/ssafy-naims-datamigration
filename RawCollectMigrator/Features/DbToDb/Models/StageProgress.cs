namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>단계 진행 보고.</summary>
/// <param name="Stage">현재 단계.</param>
/// <param name="Index">단계 번호(1부터).</param>
/// <param name="Total">전체 단계 수.</param>
/// <param name="Message">화면에 띄울 문구.</param>
public sealed record StageProgress(Stage Stage, int Index, int Total, string Message);
