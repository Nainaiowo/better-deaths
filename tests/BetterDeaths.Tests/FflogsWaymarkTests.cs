using System.Net;
using System.Text;
using System.Text.Json;
using BetterDeaths.WtfDig;

namespace BetterDeaths.Tests;

public sealed class FflogsWaymarkTests
{
    private static readonly FflogsFight Fight = new() { Id = 2, StartTime = 10000, EndTime = 30000, Maps = [new(79)] };
    private static readonly DateTime Origin = DateTime.UnixEpoch;
    private static FflogsEvent Event(string json) => JsonSerializer.Deserialize<FflogsEvent>(json, JsonSerializerOptions.Web)!;

    [Fact]
    public async Task ImportedDeathReviewLoadsWithoutRequestingReplayWaymarks()
    {
        var requests = 0;
        using var http = new HttpClient(new Handler(body =>
        {
            requests++;
            Assert.Contains("query FightEvents", body);
            return """{"data":{"reportData":{"report":{"events":{"data":[{"timestamp":11000,"type":"death","targetID":1}]}}}}}""";
        }));
        using var client = new FflogsClient(http, FflogsClient.UserEndpoint, _ => Task.FromResult("test-token"));
        var report = new FflogsReportSummary { Code = "test", Actors = [new() { Id = 1, Type = "Player", Name = "Player" }] };
        var fight = new FflogsFight { Id = 2, StartTime = 10000, EndTime = 30000, FriendlyPlayers = [1] };
        var pull = await FflogsDeathReview.Load(client, report, fight, _ => default, _ => 0, default);

        Assert.Single(pull.Deaths);
        Assert.Equal(1, requests);
        var local = new RecordedPullSummary(pull.CapturedAtUtc, pull.Reason, 0, "", pull.PullElapsedSeconds, 1)
            { PullNumber = fight.Id };
        Assert.False(local.IsFflogsImport);
        Assert.True((local with { PullGroupId = pull.PullGroupId }).IsFflogsImport);
    }

    [Fact]
    public void EightPrePullWaymarksUseTheirRecordedCoordinatesAndSurviveScrubbing()
    {
        var layout = Enumerable.Range(1, 8).Select(i => new FflogsWaymark(i, 10001 - i, 8500 + i, 79, 2000, null)).ToArray();
        var events = new[] {
            Event("""{"type":"worldmarkerplaced","timestamp":10000,"icon":1,"x":10000,"y":8501}"""),
            Event("""{"type":"worldmarkerremoved","timestamp":14250,"icon":1}"""),
            Event("""{"type":"worldmarkerplaced","timestamp":16500,"icon":1,"x":0,"y":-1000}"""),
            Event("""{"type":"worldmarkerplaced","timestamp":17000,"icon":2,"x":1}"""),
            Event("""{"type":"worldmarkerplaced","timestamp":18000,"icon":9,"x":1,"y":1}"""),
        };
        var pull = FflogsDeathReview.Build(new() { Code = "test" }, Fight, events, _ => default, _ => 0, layout: layout);
        var marks = pull.ReplayWorldMarkers;
        Assert.Equal("ABCD1234", string.Concat(marks.Take(8).Select(m => m.Label)));
        Assert.All(marks.Take(8), m => Assert.Equal((Origin.AddSeconds(10), 0f, true), (m.SeenAtUtc, m.PullElapsedSeconds, m.Active)));
        Assert.Equal((100f, 85.01f), (marks[0].X, marks[0].Z));
        Assert.Equal(10, marks.Count);
        Assert.Equal((false, 4.25f), (marks[8].Active, marks[8].PullElapsedSeconds));
        Assert.Equal((true, 6.5f, 0f, -10f), (marks[9].Active, marks[9].PullElapsedSeconds, marks[9].X, marks[9].Z));
        Assert.Empty(pull.ReplayMarkers);
    }

    [Fact]
    public void PrePullHistoryRequiresTheRightMapAndDiscardsPlacementsFromBeforeZoneEntry()
    {
        var events = new[] {
            Event("""{"type":"worldmarkerplaced","timestamp":100,"mapID":79,"icon":1,"x":100,"y":200}"""),
            Event("""{"type":"zonechange","timestamp":4000}"""),
            Event("""{"type":"worldmarkerplaced","timestamp":5001,"mapID":80,"icon":2,"x":100,"y":200}"""),
            Event("""{"type":"worldmarkerplaced","timestamp":5002,"icon":3,"x":100,"y":200}"""),
            Event("""{"type":"worldmarkerplaced","timestamp":5003,"mapID":79,"icon":4,"x":100,"y":200}"""),
            Event("""{"type":"worldmarkerremoved","timestamp":9000,"icon":4}"""),
            Event("""{"type":"worldmarkerplaced","timestamp":9900,"mapID":79,"icon":5,"x":5300,"y":6700}"""),
        };
        var marker = Assert.Single(FflogsWaymarkReplay.Build(Origin, Fight, events, null));
        Assert.Equal(("1", 0f, 53f, 67f), (marker.Label, marker.PullElapsedSeconds, marker.X, marker.Z));
    }

    [Fact]
    public void OlderIntervalCannotRemoveReplacementAndOtherMapsAreHidden()
    {
        FflogsWaymark[] layout = [
            new(1, 100, 200, 79, 9000, 12000), new(1, 300, 400, 79, 11000, 15000),
            new(2, 300, 400, 80, 9000, null), new(3, 50, 50, 79, 1000, 9900),
            new(4, null, 2, 79, 10000, null), new(5, double.NaN, 3, 79, 10000, null),
        ];
        var marks = FflogsWaymarkReplay.Build(Origin, Fight, [], layout);
        Assert.Equal(new (float, bool, float)[]{(0,true,1),(1,true,3),(5,false,3)}, marks.Select(m => (m.PullElapsedSeconds,m.Active,m.X)));
        Assert.All(marks, m => Assert.Equal("A", m.Label));
    }

    [Fact]
    public async Task PermissionFailureIsRememberedForTheSignInAndAnEmptyLayoutIsDistinct()
    {
        var count = 0;
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        var session = first.Token;
        using var http = new HttpClient(new Handler(req => {
            Assert.Contains("evaluateScript",req);
            return ++count == 1 ? """{"data":{"reportComponentData":null},"errors":[{"message":"Unauthorized"}]}""" :
                """{"data":{"reportComponentData":{"evaluateScript":{"output":{"component":"JsonTree","props":{"fights":[{"id":2,"start":10000,"markers":[]}]}},"error":null}}}}""";
        }));
        using var client = new FflogsClient(http, FflogsClient.UserEndpoint, _ => Task.FromResult("dummy"), () => session);
        Assert.Null((await client.FetchWaymarksAsync("report", Fight, default)).Markers);
        Assert.NotNull((await client.FetchWaymarksAsync("report", Fight, default)).Notice);
        Assert.Equal(1, count);
        session = second.Token;
        var result = await client.FetchWaymarksAsync("report", Fight, default);
        Assert.Empty(result.Markers!);
        Assert.Null(result.Notice);
        Assert.Equal(2, count);
    }

    private sealed class Handler(Func<string,string> reply) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            new(HttpStatusCode.OK) { Content = new StringContent(reply(await request.Content!.ReadAsStringAsync(cancellationToken)), Encoding.UTF8, "application/json") };
    }
}
