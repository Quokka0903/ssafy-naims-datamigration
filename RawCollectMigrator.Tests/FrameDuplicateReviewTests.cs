using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

public sealed class FrameDuplicateReviewTests
{
    private static Dictionary<string, object?> Row(long id, int parent = 7, float feature = 1)
    {
        var row = new Dictionary<string, object?>
        {
            ["FRAME_ID"] = id, ["TR_ID"] = parent, ["MFB_NO"] = 32,
            ["DATE_SET_CHNG"] = new DateTime(2020, 1, 1).AddSeconds(id), ["DET_COUNT"] = 1,
        };
        for (int i = 1; i <= 32; i++) row[$"MFB_VALUE_{i}"] = feature;
        return row;
    }

    [Fact]
    public void Same_features_with_different_original_ids_and_dates_require_a_user_choice()
    {
        var candidates = FrameDuplicateReview.Find([Row(1), Row(2)]);
        Assert.Equal(2, candidates.Count);
        Assert.Equal(candidates[0].GroupKey, candidates[1].GroupKey);
        Assert.NotEqual(candidates[0].ChangedAt, candidates[1].ChangedAt);
        Assert.All(candidates, c => Assert.Null(FrameDuplicateReview.DecisionFor(c, candidates, new Dictionary<string, FrameDuplicateDecision>())));
    }

    [Fact]
    public void Different_parents_or_features_are_not_grouped_together()
    {
        Assert.Empty(FrameDuplicateReview.Find([Row(1), Row(2, parent: 8), Row(3, feature: 2)]));
    }

    [Fact]
    public void Duplicate_requires_an_explicit_separate_root_in_the_same_group()
    {
        var all = FrameDuplicateReview.Find([Row(1), Row(2), Row(3, parent: 8), Row(4, parent: 8)]);
        var first = all.Single(c => c.SourcePk == 1);
        var second = all.Single(c => c.SourcePk == 2);
        var decisions = new Dictionary<string, FrameDuplicateDecision>
        {
            [second.Key] = new(FrameDuplicateDecision.Duplicate, second.Fingerprint, 1),
        };
        Assert.Null(FrameDuplicateReview.DecisionFor(second, all, decisions));
        decisions[first.Key] = new(FrameDuplicateDecision.Separate, first.Fingerprint);
        Assert.NotNull(FrameDuplicateReview.DecisionFor(second, all, decisions));
        decisions[second.Key] = new(FrameDuplicateDecision.Duplicate, second.Fingerprint, 3);
        Assert.Null(FrameDuplicateReview.DecisionFor(second, all, decisions));
    }

    [Fact]
    public void A_changed_source_snapshot_invalidates_previous_choices()
    {
        var old = FrameDuplicateReview.Find([Row(1), Row(2)]);
        var decision = new Dictionary<string, FrameDuplicateDecision>
        { [old[0].Key] = new(FrameDuplicateDecision.Separate, old[0].Fingerprint) };
        var changed = Row(1); changed["DET_COUNT"] = 2;
        var current = FrameDuplicateReview.Find([changed, Row(2)]);
        Assert.Null(FrameDuplicateReview.DecisionFor(current[0], current, decision));
    }

    [Fact]
    public void Unreviewed_candidates_allow_rehearsal_but_block_commit()
    {
        var all=FrameDuplicateReview.Find([Row(1),Row(2)]);
        var choices=new Dictionary<string,FrameDuplicateDecision>();
        FrameDuplicateReview.RequireDecisions(RunMode.Trial,all,choices);
        Assert.Throws<InvalidOperationException>(()=>FrameDuplicateReview.RequireDecisions(RunMode.Commit,all,choices));
        foreach(var row in all) choices[row.Key]=new(FrameDuplicateDecision.Separate,row.Fingerprint);
        FrameDuplicateReview.RequireDecisions(RunMode.Commit,all,choices);
    }

    [Fact]
    public void Snapshot_roundtrip_keeps_the_same_source_fingerprint()
    {
        var rows=new[]{Row(1),Row(2)};
        var before=FrameDuplicateReview.Find(rows);
        var json=System.Text.Json.JsonSerializer.Serialize(rows);
        var after=FrameDuplicateReview.Find(FrameDuplicateReview.ReadSnapshot(json));
        Assert.Equal(before.Select(c=>c.Fingerprint),after.Select(c=>c.Fingerprint));
    }

    [Fact]
    public void Separate_and_duplicate_choices_follow_different_mapping_branches()
    {
        var all=FrameDuplicateReview.Find([Row(1),Row(2)]);
        var choices=all.ToDictionary(c=>c.Key,c=>new FrameDuplicateDecision(FrameDuplicateDecision.Separate,c.Fingerprint));
        var ids=new IdRemapper(); ids.Add("TR_FRAME",1,41);
        Assert.Null(FrameDuplicateReview.CanonicalTarget(choices[all[1].Key],ids));
        Assert.False(ids.TryGet("TR_FRAME",2,out _));
        choices[all[1].Key]=new(FrameDuplicateDecision.Duplicate,all[1].Fingerprint,1);
        var duplicate=FrameDuplicateReview.DecisionFor(all[1],all,choices);
        Assert.NotNull(duplicate);
        Assert.Equal(41L,FrameDuplicateReview.CanonicalTarget(duplicate!,ids));
        Assert.Null(FrameDuplicateReview.CanonicalTarget(duplicate!,new IdRemapper()));
    }

    [Fact]
    public void Choices_are_scoped_to_the_source_and_not_to_its_password()
    {
        var first=FrameDuplicateReview.SourceScope("Oracle","Odbc","Dbq=localhost:1522/NAIMS12;Uid=a;Pwd=one;");
        var passwordChanged=FrameDuplicateReview.SourceScope("Oracle","Odbc","Dbq=localhost:1522/NAIMS12;Uid=a;Pwd=two;");
        var other=FrameDuplicateReview.SourceScope("Oracle","Odbc","Dbq=localhost:1522/OTHER;Uid=a;Pwd=one;");
        Assert.Equal(first,passwordChanged); Assert.NotEqual(first,other);
        var source=FrameDuplicateReview.Find([Row(1),Row(2)],first);
        var target=FrameDuplicateReview.Find([Row(1),Row(2)],other);
        var decisions=source.ToDictionary(c=>c.Key,c=>new FrameDuplicateDecision(FrameDuplicateDecision.Separate,c.Fingerprint));
        Assert.Null(FrameDuplicateReview.DecisionFor(target[0],target,decisions));
    }
}
