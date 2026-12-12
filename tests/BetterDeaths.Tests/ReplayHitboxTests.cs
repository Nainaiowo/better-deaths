using System.Text.Json;
using BetterDeaths.WtfDig;

namespace BetterDeaths.Tests;

public sealed class ReplayHitboxTests
{
    private static readonly ReplayPositionSnapshot Enemy = new(DateTime.UnixEpoch, 0, "enemy:40000001", "Kefka",
        ReplayActorKind.Enemy, 2000, 0x40000001, 0, "", 100, 0, 100, 0, 100, 0, 100, false, true);

    [Fact]
    public void DirectMeasurementsTakePriorityOverGameIdsAndCastEvidence()
    {
        var casts = new Dictionary<uint, float> { [Enemy.EntityId] = 6.02f };
        var observed = Enemy with { HitboxRadius = 7.25f, BattleNpcBaseId = 0x4C35 };
        Assert.Equal(7.25f, ReplayHitboxes.ForSample(observed, casts, false));
        Assert.Equal(3.8f, ReplayHitboxes.ForSample(observed with { HitboxRadius = 0 }, casts, false));
        Assert.Equal(6.02f, ReplayHitboxes.ForSample(Enemy, casts, false));
        Assert.Equal(0, ReplayHitboxes.ForSample(Enemy with { ActorKey = "report:1" }, casts, false));
        Assert.Equal(0, ReplayHitboxes.ForSample(observed with { ActorKind = ReplayActorKind.Player }, casts, false));
    }

    [Fact]
    public void LegacyCastEvidenceIsScopedToTheDutyAndRejectsConflictingSizes()
    {
        ReplayAnalyzerEventSnapshot Cast(uint id) => new(DateTime.UnixEpoch, 0, "cast", Enemy.EntityId,
            "Kefka", id, "Cast", false, 0, 0, 0, 0);
        var pull = new PullDeathSnapshot(DateTime.UnixEpoch, "", 1363, "Dancing Mad", 20, [])
            { ReplayAnalyzerEvents = [Cast(50179)] };
        Assert.Equal(6, ReplayHitboxes.FromRecordedActions(pull, 1094)[Enemy.EntityId]);
        Assert.Empty(ReplayHitboxes.FromRecordedActions(pull, 0));
        var conflicting = pull with { ReplayAnalyzerEvents = [Cast(50179), Cast(49740), Cast(50179)] };
        Assert.Equal(0, ReplayHitboxes.FromRecordedActions(conflicting, 1094)[Enemy.EntityId]);
        var finalBoss = Enemy with { MaxHp = 56_943_803 };
        Assert.Equal(8.01f, ReplayHitboxes.ForSample(finalBoss, new Dictionary<uint, float>(), true));
        Assert.Equal(0, ReplayHitboxes.ForSample(finalBoss, new Dictionary<uint, float>(), false));
        Assert.Equal(0, ReplayHitboxes.ForSample(finalBoss, ReplayHitboxes.FromRecordedActions(conflicting, 1094), true));
    }

    [Fact]
    public void ReportUsesRealNpcIdsAndHidesUntargetableInstances()
    {
        var fight = new FflogsFight { Id = 1, EndTime = 8000 };
        var report = new FflogsReportSummary { Code = "test", Actors = [
            new() { Id = 9, Type = "NPC", Name = "Chaos", GameID = 0x4C34 },
            new() { Id = 10, Type = "NPC", Name = "Chaos", GameID = 2_000_010 },
            new() { Id = 1, Type = "Player", Name = "Player" },
        ] };
        var pose = new FflogsResources { X = 10000, Y = 10000, MaxHitPoints = 100, HitPoints = 100 };
        FflogsEvent Targetability(int time, int value) => new() { Timestamp = time, Type = "targetabilityupdate",
            TargetID = 9, TargetInstance = 1, AdditionalData = new() { ["targetable"] = JsonSerializer.SerializeToElement(value) } };
        FflogsEvent[] events = [
            new() { Timestamp = 100, Type = "cast", SourceID = 9, SourceResources = pose },
            Targetability(200, 1),
            new() { Timestamp = 450, Type = "damage", SourceID = 1, TargetID = 9, TargetResources = pose, Amount = 100 },
            Targetability(800, 0),
            new() { Timestamp = 1000, Type = "cast", SourceID = 10, SourceResources = pose },
        ];
        var pull = FflogsDeathReview.Build(report, fight, events, _ => default, _ => 0);
        var poses = pull.ReplayPositions.Where(p => p.BattleNpcBaseId == 0x4C34).ToList();
        Assert.Equal(new[] { false, true, true, false }, poses.Select(p => p.IsTargetable));
        Assert.Equal(6, ReplayHitboxes.ForSample(poses[1], new Dictionary<uint, float>(), false));
        Assert.False(Assert.Single(pull.ReplayPositions, p => p.BattleNpcBaseId == 0).IsTargetable);
    }

    [Theory]
    [InlineData(null, false, null, 4)]
    [InlineData(null, false, 2, 2)]
    [InlineData(null, true, 2, 4)]
    [InlineData(3, false, 2, 3)]
    [InlineData(8, false, 2, null)]
    public void LoadingAReportChoosesThePullShownInReview(int? linked, bool last, int? previous, int? expected)
    {
        var report = new FflogsReportSummary { Code = "test", Fights = [
            new() { Id = 4, StartTime = 400 }, new() { Id = 2, StartTime = 200 }, new() { Id = 3, StartTime = 300 },
        ] };
        Assert.Equal(expected, FflogsClient.GetReviewFight(report, new(report.Code, linked, last), previous)?.Id);
    }
}
