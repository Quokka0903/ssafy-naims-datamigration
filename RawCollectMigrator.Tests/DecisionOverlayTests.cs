using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 고아·충돌 해결 창이 결정을 저장할 때 창에 보이지 않은 행의 결정을 지우던 문제.
/// 창은 이번 리허설에서 <b>미해결로 남은 행</b>만 보여 주는데, 예전에는 그 행들만 파일에 써서 이미 해소된 행의 결정이
/// 저장할 때마다 사라졌다(기준본으로 되돌려 다시 이관하면 처음부터 다시 정해야 했다).
/// </summary>
public sealed class DecisionOverlayTests
{
    // ── 고아(FK) 결정 ───────────────────────────────────────────

    [Fact]
    public void Fk_decisions_of_rows_not_in_this_window_survive_a_save()
    {
        var saved = new Dictionary<string, long> { ["CHARACTERISTICS|1279|VESSEL_ID"] = 7, ["IMAGE_DATA|4|VESSEL_ID"] = 0 };
        var current = new Dictionary<string, long> { ["CHARACTERISTICS|1920|VESSEL_ID"] = 9 };

        var merged = ManualFkStore.Overlay(saved, current);

        Assert.Equal(3, merged.Count);
        Assert.Equal(7, merged["CHARACTERISTICS|1279|VESSEL_ID"]);   // 창에 없던 행의 결정이 그대로 남는다
        Assert.Equal(0, merged["IMAGE_DATA|4|VESSEL_ID"]);           // 「버림」(0)도 결정이다
        Assert.Equal(9, merged["CHARACTERISTICS|1920|VESSEL_ID"]);
    }

    [Fact]
    public void A_decision_made_in_this_window_wins_over_the_saved_one()
    {
        var merged = ManualFkStore.Overlay(
            new Dictionary<string, long> { ["T|1|C"] = 5 },
            new Dictionary<string, long> { ["T|1|C"] = 0 });

        Assert.Equal(0, Assert.Single(merged).Value);
    }

    [Fact]
    public void Fk_keys_differing_only_in_case_do_not_throw()
    {
        var merged = ManualFkStore.Overlay(
            new Dictionary<string, long> { ["t|1|c"] = 5, ["T|1|C"] = 6 },   // 손으로 고친 파일 같은 경우
            new Dictionary<string, long>());

        Assert.Single(merged);
    }

    [Fact]
    public void Nothing_saved_and_nothing_decided_is_empty()
        => Assert.Empty(ManualFkStore.Overlay(new Dictionary<string, long>(), new Dictionary<string, long>()));

    // ── 파일 부재 결정 ──────────────────────────────────────────

    private static readonly string[] ShownB = ["b.wav"];

    [Fact]
    public void File_decisions_of_files_not_in_this_window_survive_and_a_shown_file_reset_to_empty_is_removed()
    {
        var saved = new Dictionary<string, DbToDbOptions.MissingFileDecision>
        {
            ["a.wav"] = new(DbToDbOptions.MissingFileDecision.Discard, null),
            ["b.wav"] = new(DbToDbOptions.MissingFileDecision.Discard, null),
        };

        // 창에는 b.wav 만 보였고 사용자가 「빈 값」(기본)으로 되돌렸다 → current 에 없다.
        var merged = ManualFileDecisionStore.Overlay(saved, ShownB, new Dictionary<string, DbToDbOptions.MissingFileDecision>());

        Assert.Equal(DbToDbOptions.MissingFileDecision.Discard, Assert.Single(merged).Value.Action);
        Assert.True(merged.ContainsKey("A.WAV"));    // 안 보인 a.wav 의 결정은 남는다(대소문자 무시)
    }

    [Fact]
    public void A_file_decision_made_in_this_window_wins()
    {
        var saved = new Dictionary<string, DbToDbOptions.MissingFileDecision> { ["b.wav"] = new(DbToDbOptions.MissingFileDecision.Discard, null) };
        var current = new Dictionary<string, DbToDbOptions.MissingFileDecision> { ["b.wav"] = new(DbToDbOptions.MissingFileDecision.Substitute, "x.wav") };

        var merged = ManualFileDecisionStore.Overlay(saved, ShownB, current);

        Assert.Equal(DbToDbOptions.MissingFileDecision.Substitute, merged["b.wav"].Action);
        Assert.Equal("x.wav", merged["b.wav"].SubstitutePath);
    }

    // ── 충돌 결정 ───────────────────────────────────────────────

    private static readonly string[] TrSnippet9 = ["TR_SNIPPET|9"];
    private static readonly string[] AiSnippet3 = ["AI_SNIPPET|3"];

    private static DbToDbOptions.ConflictDecision Overwrite() => new(DbToDbOptions.ConflictDecision.Overwrite, null);

    [Fact]
    public void Conflict_decisions_of_rows_not_shown_survive_a_save()
    {
        var saved = new Dictionary<string, DbToDbOptions.ConflictDecision> { ["AI_SNIPPET|3"] = Overwrite() };
        var current = new Dictionary<string, DbToDbOptions.ConflictDecision> { ["TR_SNIPPET|9"] = Overwrite() };

        var merged = ManualConflictStore.Overlay(saved, TrSnippet9, current);

        Assert.Equal(2, merged.Count);
        Assert.Contains("AI_SNIPPET|3", merged.Keys);
        Assert.Contains("TR_SNIPPET|9", merged.Keys);
    }

    [Fact]
    public void A_shown_row_set_back_to_keep_is_removed_from_the_file()
    {
        // 창이 보여 준 행을 「유지」로 되돌리면(기본값은 파일에 쓰지 않는다) 이전 결정이 파일에서 빠져야 한다.
        var saved = new Dictionary<string, DbToDbOptions.ConflictDecision> { ["AI_SNIPPET|3"] = Overwrite() };

        var merged = ManualConflictStore.Overlay(saved, AiSnippet3,
            new Dictionary<string, DbToDbOptions.ConflictDecision>());

        Assert.Empty(merged);
    }

    [Fact]
    public void Conflict_overlay_matches_keys_ignoring_case()
    {
        var saved = new Dictionary<string, DbToDbOptions.ConflictDecision> { ["ai_snippet|3"] = Overwrite() };

        var merged = ManualConflictStore.Overlay(saved, AiSnippet3,
            new Dictionary<string, DbToDbOptions.ConflictDecision>());

        Assert.Empty(merged);
    }
}
