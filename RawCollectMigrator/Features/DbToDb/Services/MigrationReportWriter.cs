using System.Data;
using System.Text;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 이관 종합 보고서 파일을 쓴다(<see cref="DbToDbExecutor"/> 에서 분리).
/// 접속 정보(비밀번호 가림) · 테이블별 집계 · 소스 PK → 타겟 RECORD_ID 매핑 · 오류.
/// </summary>
internal sealed class MigrationReportWriter
{
    private readonly DbToDbOptions _opt;
    private readonly CryptoContext _crypto;
    private readonly IdRemapper _ids;

    /// <param name="opt">이관 옵션.</param>
    /// <param name="crypto">복호화 상태(보고서에 진단 문구를 남긴다).</param>
    /// <param name="ids">소스 PK → 타겟 RECORD_ID 매핑.</param>
    internal MigrationReportWriter(DbToDbOptions opt, CryptoContext crypto, IdRemapper ids)
    {
        _opt = opt;
        _crypto = crypto;
        _ids = ids;
    }
    /// <summary>커넥션 문자열에서 비밀번호만 가린다(보고서·로그 노출 방지).</summary>
    internal static string MaskConn(string conn) => RawCollectMigrator.Infrastructure.SecretStore.Mask(conn);

    /// <summary>
    /// 이관 종합 보고서를 파일로 남긴다. exe 옆 logs\dbtodb_report_&lt;stamp&gt;.txt.
    ///   ① 접속 정보(비번 마스킹)·실행방식·복호화 규칙
    ///   ② 테이블별 소스/적재/재사용/건너뜀/오류 집계
    ///   ③ 소스 PK → 타겟 RECORD_ID 매핑 (테이블별)
    ///   ④ 오류 표본
    /// </summary>
    internal string WriteReportFile(MigrationReport report, string modeLabel, string stamp, string? abortNote = null, string? abortStatus = null)
    {
        var dir = System.IO.Path.Combine(AppContext.BaseDirectory, "logs");
        System.IO.Directory.CreateDirectory(dir);
        var path = System.IO.Path.Combine(dir, $"dbtodb_report_{stamp}.txt");

        var sb = new StringBuilder();
        sb.AppendLine("════════════════════════════════════════════════════════════");
        sb.AppendLine($"  DB → DB 이관 종합 보고서");
        sb.AppendLine($"  생성: {DateTime.Now:yyyy-MM-dd HH:mm:ss}   실행방식: {modeLabel}");
        sb.AppendLine("════════════════════════════════════════════════════════════");
        sb.AppendLine();
        if (abortNote != null)
        {
            // [NAIMS-ISSUE:ABORT-REPORT] 중단된 실행 — 단일 트랜잭션이라 DB 에는 아무것도 남지 않는다.
            sb.AppendLine("[중단] " + (abortStatus ?? "이 실행은 끝까지 가지 못했다 — 트랜잭션을 롤백했으므로 타겟 DB 에는 반영된 것이 없다."));
            sb.AppendLine($"  사유 : {abortNote}");
            sb.AppendLine("  아래 집계는 중단 시점까지 끝난 표만 담는다" + (abortStatus == null ? "(적재 수치는 롤백으로 사라졌다)." : "."));
            sb.AppendLine();
        }
        sb.AppendLine("[접속 정보]");
        sb.AppendLine($"  소스 : {DbProvider.DisplayName(_opt.SourceKind)}  {MaskConn(_opt.SourceConnStr)}");
        sb.AppendLine($"  타겟 : MsSQL/NAIMS2  {MaskConn(_opt.TargetConnStr)}");
        sb.AppendLine($"  복호화 규칙 : {_crypto.RuleDescription()}");
        if (_opt.ClassFilter.Count > 0)
            sb.AppendLine($"  CLASS 필터 : {string.Join(", ", _opt.ClassFilter)}");
        sb.AppendLine(_opt.EmptyOnMissingFile
            ? "  파일 부재   : 빈 blob 으로 적재 (행을 살림)"
            : "  파일 부재   : 해당 행 스킵");
        sb.AppendLine(_opt.RebuildTargets
            ? "  적재 방식   : 전량 재구축 (대상 타겟을 비우고 처음부터 — 멱등 대조 없음)"
            : "  적재 방식   : 멱등 보충 (기존 행은 재사용하고 없는 것만 추가)");
        if (_opt.ForceReimportTables.Count > 0)
            sb.AppendLine($"  강제 재이관 : {string.Join(", ", _opt.ForceReimportTables)}");
        sb.AppendLine();

        sb.AppendLine("[테이블별 집계]  소스 / 적재 / 재사용 / 건너뜀 / 오류");
        foreach (var t in report.Tables)
            sb.AppendLine($"  {t.Source,-22} → {t.Target,-28} {t.SourceRows,6} /{t.Inserted,6} /{t.Reused,6} /{t.Skipped,6} /{t.Errors.Count,5}");
        sb.AppendLine($"  {"합계",-22}   {"",-28} {"",6} /{report.TotalInserted,6} /{report.TotalReused,6} /{report.TotalSkipped,6} /{report.TotalErrors,5}");
        sb.AppendLine();

        AppendFrameReview(sb, report);
        sb.Append(BuildConflictSection(report));

        // 중단이면 매핑은 롤백된 행의 id 라 실제 DB 와 맞지 않는다 — 적지 않는다.
        if (abortNote == null)
        {
            sb.AppendLine("[소스 PK → 타겟 RECORD_ID 매핑]  (재사용/신규 모두 포함)");
            string? curTable = null;
            foreach (var (table, srcId, tgtId) in _ids.Entries())
            {
                if (table != curTable) { sb.AppendLine($"  ── {table} ──"); curTable = table; }
                sb.AppendLine($"     {srcId,12} → {tgtId,12}");
            }
            sb.AppendLine();
        }

        var withErr = report.Tables.Where(t => t.Errors.Count > 0).ToList();
        if (withErr.Count > 0)
        {
            sb.AppendLine("[오류 표본]");
            foreach (var t in withErr)
            {
                sb.AppendLine($"  ── {t.Source} ({t.Errors.Count}건) ──");
                foreach (var e in t.Errors) sb.AppendLine($"     {e}");
            }
        }

        System.IO.File.WriteAllText(path, sb.ToString(), new System.Text.UTF8Encoding(false));
        return path;
    }
    /// <summary>
    /// 멱등 충돌 요약 — 복합 자연키로 「이미 있다」고 재사용한 행 중 <b>소스에서 오는 값과 타겟 값이 다른</b> 것(표별 건수와 다른 컬럼).
    /// 재사용은 키만 맞으면 값은 보지 않으므로, 이것이 「재사용한 행이 소스와 정말 같은가」에 대한 유일한 증거다 —
    /// 그런데 종전 보고서 파일에는 없어 밤샘 실행에서 정밀도를 가늠할 방법이 없었다(게이트 화면은 건수만 보인다).
    /// <b>값은 적지 않는다</b> — 복호화한 이름 등 실명이 보고서 파일에 남지 않게(사후 검증의 이름 판독과 같은 방침).
    /// 범위: 복합키 재사용 행만 비교한다(자연키 재사용·부모단위 스킵·링크 재사용 행은 비교하지 않는다). 표당 기록 상한 300건.
    /// </summary>
    internal static string BuildConflictSection(MigrationReport report)
    {
        var withConflicts = report.Tables.Where(t => t.Conflicts.Count > 0).ToList();
        var sb = new StringBuilder();
        if (withConflicts.Count == 0)
        {
            sb.AppendLine("[멱등 충돌] 없음 — 복합키로 재사용한 행 중 값이 소스와 다른 행이 없다(값은 비교했고, 자연키·부모단위·링크 재사용 행은 비교 대상이 아니다)");
            sb.AppendLine();
            return sb.ToString();
        }

        sb.AppendLine("[멱등 충돌 — 복합키로 재사용했는데 소스와 값이 다른 행]  (값은 적지 않는다 · 표당 기록 상한 300건)");
        foreach (var t in withConflicts)
        {
            var columns = t.Conflicts.SelectMany(c => c.Diffs).GroupBy(d => d.Column, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => $"{g.Key}×{g.Count()}");
            sb.AppendLine($"  {t.Source,-22} → {t.Target,-28} {t.Conflicts.Count,4}행  다른 컬럼: {string.Join(", ", columns)}");
        }
        sb.AppendLine($"  합계 {withConflicts.Sum(t => t.Conflicts.Count)}행 — 정할 것은 게이트 화면의 [멱등 충돌 해결](유지가 기본)");
        sb.AppendLine();
        return sb.ToString();
    }

    private void AppendFrameReview(StringBuilder sb, MigrationReport report)
    {
        foreach (var table in report.Tables.Where(t => t.FrameDuplicateCandidates.Count > 0))
        {
            sb.AppendLine("[프레임 중복 후보 — 사용자 판정]");
            foreach (var candidate in table.FrameDuplicateCandidates)
            {
                var choice = FrameDuplicateReview.DecisionFor(candidate, table.FrameDuplicateCandidates, _opt.FrameDuplicateDecisions);
                var action = choice?.Action == FrameDuplicateDecision.Separate ? "별개 수용"
                    : choice?.Action == FrameDuplicateDecision.Duplicate ? $"중복: 대표 원본 {choice.CanonicalSourcePk}" : "미결";
                sb.AppendLine($"  FRAME_ID={candidate.SourcePk} TR_ID={candidate.ParentSourcePk} 변경={candidate.ChangedAt:O} · {action}");
            }
            sb.AppendLine();
        }
    }}
