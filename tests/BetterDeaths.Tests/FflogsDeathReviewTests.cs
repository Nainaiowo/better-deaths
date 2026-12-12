using BetterDeaths.WtfDig;

namespace BetterDeaths.Tests;

public sealed class FflogsDeathReviewTests
{
    private static readonly FflogsFight Fight = new() { Id = 2, StartTime = 1000, EndTime = 95000, FriendlyPlayers = [1] };
    private static readonly FflogsReportSummary Report = new()
    {
        Code = "test", Actors = [new() { Id = 1, Type = "Player", SubType = "Warrior", Name = "Player" },
            new() { Id = 2, Type = "NPC", SubType = "Boss", Name = "Boss" }],
        Abilities = [new() { GameID = 42, Name = "Strike" }, new() { GameID = 1000071, Name = "Debuff" }],
    };

    [Fact]
    public void ReportBuildsOneLandedHitAndTracksTwoLivesAndDistinctBossInstances()
    {
        var before = new FflogsResources { HitPoints = 900, MaxHitPoints = 1000, Absorb = 15, X = 9925, Y = 10050 };
        var after = new FflogsResources { HitPoints = 0, MaxHitPoints = 1000, X = 9900, Y = 10050 };
        var actor = new FflogsResources { HitPoints = 1000, MaxHitPoints = 1500, X = 10000, Y = 9900 };
        FflogsEvent[] events = [
            new() { Timestamp = 1010, Type = "cast", SourceID = 1, SourceResources = before },
            new() { Timestamp = 1015, Type = "applydebuff", SourceID = 2, TargetID = 1, AbilityGameID = 1000071, Duration = 5000 },
            new() { Timestamp = 1020, Type = "calculateddamage", SourceID = 2, TargetID = 1, SourceResources = actor, AbilityGameID = 42, Amount = 1200 },
            new() { Timestamp = 1030, Type = "damage", SourceID = 2, TargetID = 1, TargetResources = after, AbilityGameID = 42, Amount = 900, Overkill = 300 },
            new() { Timestamp = 1040, Type = "death", SourceID = 2, TargetID = 1, KillingAbilityGameID = 42 },
            new() { Timestamp = 1040, Type = "death", SourceID = 2, TargetID = 1, KillingAbilityGameID = 42 },
            new() { Timestamp = 1050, Type = "removedebuff", SourceID = 2, TargetID = 1, AbilityGameID = 1000071 },
            new() { Timestamp = 85000, Type = "cast", SourceID = 2, SourceInstance = 2, SourceResources = actor, TargetID = 1, TargetResources = before },
            new() { Timestamp = 86000, Type = "death", TargetID = 1 },
        ];
        var pull = FflogsDeathReview.Build(Report, Fight, events, _ => new(10, DamageType.Magic), _ => 20);
        Assert.Equal(2, pull.Deaths.Count);
        var death = pull.Deaths[0];
        var hit = Assert.Single(death.RecentEvents);
        Assert.Same(hit, death.LikelyCause);
        Assert.Equal((1200u, 900u, 150u, 0u), (hit.Amount, hit.CurrentHp, hit.ShieldHp, hit.ResultCurrentHp));
        Assert.Equal(71u, Assert.Single(hit.Statuses).Id);
        Assert.Null(pull.Deaths[1].LikelyCause);
        Assert.Empty(pull.Deaths[1].RecentEvents);
        Assert.Empty(pull.Deaths[1].StatusesAtDeath);
        Assert.Equal(2, pull.ReplayDebuffs.Count);
        Assert.Equal(21u, death.ClassJobId);
        Assert.Equal(2, pull.ReplayPositions.Where(p => p.ActorKind == ReplayActorKind.Enemy).Select(p => p.EntityId).Distinct().Count());
        Assert.Equal(99.25f, pull.ReplayPositions.First().X);
        Assert.All(pull.ReplayPositions, p => Assert.Equal(0f, p.HitboxRadius));
    }

    [Fact]
    public void NumericDirectHitStatAndLandedHitFlagCanShareAnEventPage()
    {
        var page = System.Text.Json.JsonSerializer.Deserialize<FflogsEvent[]>(
            """[{"type":"combatantinfo","directHit":2232},{"type":"damage","directHit":true}]""",
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        Assert.Null(page[0].DirectHit);
        Assert.True(page[1].DirectHit);
    }

    [Fact]
    public void ResolveOnlyGeometryAndMarksKeepTheirReportedTimesAndActors()
    {
        var fight = new FflogsFight { Id = 2, EncounterID = 1085, EndTime = 20000, FriendlyPlayers = [1] };
        var pose = new FflogsResources { X = 500, Y = 600, Facing = 0, HitPoints = 1, MaxHitPoints = 1 };
        FflogsEvent[] events = [
            new() { Timestamp = 2000, Type = "begincast", SourceID = 2, AbilityGameID = 50179 },
            new() { Timestamp = 3000, Type = "headmarker", SourceID = 1, TargetID = -1, MarkerID = 218 },
            new() { Timestamp = 7000, Type = "cast", SourceID = 2, AbilityGameID = 50179, SourceResources = pose },
        ];
        var pull = FflogsDeathReview.Build(Report, fight, events, _ => default, _ => 0);
        var mechanic = Assert.Single(pull.ReplayMechanics);
        Assert.Equal((7f, 5f, 6f, "impact"), (mechanic.PullElapsedSeconds, mechanic.X, mechanic.Z, mechanic.RawEventKind));
        var marker = Assert.Single(pull.ReplayMarkers);
        Assert.Equal(("Player", 218u, 3f), (marker.ActorName, marker.MarkerId, marker.PullElapsedSeconds));
    }

    [Fact]
    public void MissingCoordinatesDoNotPlaceActorsAtTheOrigin()
    {
        FflogsEvent[] events = [
            new() { Timestamp = 1500, Type = "cast", SourceID = 1, SourceResources = new() { MaxHitPoints = 1000, HitPoints = 800, X = 50 } },
            new() { Timestamp = 1600, Type = "death", TargetID = 1 },
        ];
        var pull = FflogsDeathReview.Build(Report, Fight, events, _ => default, _ => 0);
        Assert.Empty(pull.ReplayPositions);
        Assert.Equal(800u, Assert.Single(Assert.Single(pull.Deaths).HpHistory).CurrentHp);
    }
}
