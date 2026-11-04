using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.ViewModels;

/// <summary>
/// DB→DB 화면이 띄우는 하위 창들. ViewModel 은 창을 직접 만들지 않고 이 창구로 부탁한다
/// (뷰가 구현한다 — 창 소유자 지정 등 화면 사정은 뷰의 몫).
/// </summary>
public interface IDbToDbWindows
{
    /// <summary>이관 결과 창(비모달).</summary>
    void ShowResult(MigrationReport report, DbToDbOptions options);

    /// <summary>게이트 채점표를 검토 전용으로 연다(모달, 승인받지 않음).</summary>
    void ReviewGate(GateScore gate, DbToDbOptions options, string sessionDir, MigrationReport? trial);

    /// <summary>게이트 승인 창(모달). 승인하면 승인자, 아니면 null.</summary>
    string? ApproveGate(GateScore gate, DbToDbOptions options, string sessionDir, MigrationReport? trial);

    /// <summary>그램 미리보기 창(모달). 경로가 있으면 미리 채운다.</summary>
    void ShowGramPreview(string? path);
}
