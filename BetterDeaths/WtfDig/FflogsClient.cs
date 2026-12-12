using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BetterDeaths.WtfDig;

internal sealed partial class FflogsClient : IWtfDigEventSource, IDisposable
{
    internal static readonly Uri UserEndpoint = new("https://www.fflogs.com/api/v2/user");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient httpClient;
    private readonly Uri endpoint;
    private readonly Func<CancellationToken, Task<string>> getToken;
    private readonly Func<CancellationToken> sessionToken;
    private readonly bool ownsClient;
    private readonly Dictionary<string, (object Data, DateTime Expires)> cache = [];
    private CancellationToken cacheSession;

    internal FflogsClient(HttpClient httpClient, Uri endpoint, Func<CancellationToken, Task<string>> getToken,
        Func<CancellationToken>? sessionToken = null, bool ownsClient = false)
    {
        this.httpClient = httpClient;
        this.endpoint = endpoint;
        this.getToken = getToken;
        this.sessionToken = sessionToken ?? (() => CancellationToken.None);
        this.ownsClient = ownsClient;
        if (!httpClient.DefaultRequestHeaders.UserAgent.Any())
            httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("BetterDeaths/FFLogsAnalyzer");
    }

    public void Dispose()
    {
        if (ownsClient) httpClient.Dispose();
    }

    internal static FflogsReportInput? ParseReportInput(string input)
    {
        var value = input.Trim();
        if (value.Length == 0)
        {
            return null;
        }

        if (BareReportCodeRegex().IsMatch(value))
        {
            return new FflogsReportInput(value, null, false);
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var match = ReportPathRegex().Match(uri.AbsolutePath);
        if (!match.Success)
        {
            return null;
        }

        var fightValue = FindParameter(uri.Query, "fight") ?? FindParameter(uri.Fragment, "fight");
        if (string.Equals(fightValue, "last", StringComparison.OrdinalIgnoreCase))
        {
            return new FflogsReportInput(match.Groups[1].Value, null, true);
        }

        return int.TryParse(fightValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var fightId)
            ? new FflogsReportInput(match.Groups[1].Value, fightId, false)
            : new FflogsReportInput(match.Groups[1].Value, null, false);
    }

    internal static FflogsFight? GetReviewFight(FflogsReportSummary report, FflogsReportInput link, int? previousFightId)
    {
        if (link.FightId is { } explicitId) return report.Fights.FirstOrDefault(f => f.Id == explicitId);
        if (!link.UseLastFight && previousFightId is { } previous && report.Fights.FirstOrDefault(f => f.Id == previous) is { } selected)
            return selected;
        return report.Fights.MaxBy(f => f.StartTime);
    }

    internal async Task<FflogsReportSummary> FetchReportSummaryAsync(string code, CancellationToken cancellationToken)
    {
        var data = await CallAsync<ReportSummaryData>(
            ReportQuery,
            new Dictionary<string, object?> { ["code"] = code },
            cancellationToken, 30).ConfigureAwait(false);
        var report = data.ReportData?.Report;
        if (report is null)
        {
            throw new InvalidOperationException("Report not found, still processing, or private.");
        }

        return new FflogsReportSummary
        {
            Code = code,
            Title = report.Title,
            StartTime = report.StartTime,
            EndTime = report.EndTime,
            Zone = report.Zone,
            Fights = report.Fights ?? [],
            Abilities = report.MasterData?.Abilities ?? [],
            Actors = report.MasterData?.Actors ?? [],
        };
    }

    public async Task<IReadOnlyList<FflogsEvent>> FetchAllEventsAsync(
        FflogsEventQuery query,
        CancellationToken cancellationToken)
    {
        var events = new List<FflogsEvent>();
        var startTime = query.StartTime;
        var complete = false;
        for (var page = 0; page < 200; page++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var variables = new Dictionary<string, object?>
            {
                ["code"] = query.Code,
                ["fightID"] = query.FightId,
                ["hostilityType"] = query.HostilityType.ToString(),
                ["startTime"] = startTime,
                ["endTime"] = query.EndTime,
                ["includeResources"] = query.IncludeResources,
            };
            if (query.DataType is { } dataType)
            {
                variables["dataType"] = dataType.ToString();
            }

            if (query.AbilityId is { } abilityId)
            {
                variables["abilityID"] = abilityId;
            }

            if (!string.IsNullOrWhiteSpace(query.FilterExpression))
            {
                variables["filterExpression"] = query.FilterExpression;
            }

            var data = await CallAsync<EventsPageData>(
                EventsQuery,
                variables,
                cancellationToken, query.CacheTtl).ConfigureAwait(false);
            var eventPage = data.ReportData?.Report?.Events;
            if (eventPage?.Data is null)
            {
                throw new InvalidOperationException("The report returned no event page; comparison data is incomplete.");
            }

            events.AddRange(eventPage.Data);
            if (eventPage.NextPageTimestamp is not { } next || eventPage.Data is not { Count: > 0 })
            {
                if (eventPage.NextPageTimestamp is not null)
                {
                    throw new InvalidOperationException("The report returned an empty unfinished event page.");
                }
                complete = true;
                break;
            }

            if (next <= startTime)
            {
                throw new InvalidOperationException("FFLogs returned a repeated event page.");
            }

            startTime = next;
        }

        return complete ? events : throw new InvalidOperationException("The report event limit was reached; comparison data is incomplete.");
    }

    internal static int EventsCacheTtl(FflogsReportSummary report, FflogsFight fight, DateTime? nowUtc = null)
    {
        var reportStart = DateTimeOffset.FromUnixTimeMilliseconds((long)report.StartTime).UtcDateTime;
        var endedAt = reportStart.AddMilliseconds(fight.EndTime);
        return (nowUtc ?? DateTime.UtcNow) - endedAt > TimeSpan.FromMinutes(2)
            ? 60 * 60 * 48
            : 0;
    }

    private async Task<T> CallAsync<T>(
        string query,
        IReadOnlyDictionary<string, object?> variables,
        CancellationToken cancellationToken, int ttl = 0)
    {
        var session = sessionToken();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session);
        cancellationToken = linked.Token;
        cancellationToken.ThrowIfCancellationRequested();
        var key = ttl > 0 ? query + JsonSerializer.Serialize(variables) : null;
        lock (cache)
        {
            if (session != cacheSession) { cache.Clear(); cacheSession = session; }
            if (key != null && cache.TryGetValue(key, out var hit) && hit.Expires > DateTime.UtcNow)
                return (T)hit.Data;
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new { query, variables }, options: JsonOptions),
        };
        var token = await getToken(cancellationToken).ConfigureAwait(false);
        request.Headers.Authorization = new("Bearer", token);
        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("FFLogs took too long to respond. Try again.");
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException("Could not reach FFLogs. Check your connection and try again.");
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new InvalidOperationException(BuildRateLimitMessage());
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new InvalidOperationException("FFLogs rejected the sign-in. Disconnect and reconnect in Options.");
            ApiResponse<T>? body;
            try
            {
                body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(JsonOptions, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is JsonException or NotSupportedException)
            {
                throw new InvalidOperationException($"FFLogs returned an unexpected response ({(int)response.StatusCode}).", exception);
            }


            if (!response.IsSuccessStatusCode || !string.IsNullOrWhiteSpace(body?.Error))
            {
                throw new InvalidOperationException(body?.Error ?? $"FFLogs request failed ({(int)response.StatusCode}).");
            }

            if (body?.Errors is { Count: > 0 })
            {
                var message = string.Join("; ", body.Errors.Select(error => error.Message));
                if (message.Contains("rate limit", StringComparison.OrdinalIgnoreCase) ||
                    message.Contains("too many requests", StringComparison.OrdinalIgnoreCase) ||
                    message.Contains("exceeded", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(BuildRateLimitMessage());
                }

                throw new InvalidOperationException(message);
            }

            if (body is not { HasData: true } || body.Data is null) throw new InvalidOperationException("FFLogs returned no data.");
            if (key != null) lock (cache)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (cacheSession == session)
                    {
                        if (cache.Count >= 12 && !cache.ContainsKey(key)) cache.Remove(cache.Keys.First());
                        cache[key] = (body.Data, DateTime.UtcNow.AddSeconds(ttl));
                    }
                }
            return body.Data;
        }
    }

    // Some personal API clients are authorized for reports but not report components.
    // Remember that distinction only for this sign-in.
    private CancellationToken? unavailableComponentSession;
    internal async Task<(FflogsWaymark[]? Markers, string? Notice)> FetchWaymarksAsync(string code, FflogsFight fight, CancellationToken cancellation)
    {
        const string denied = "FFLogs did not grant access to the saved waymark layout.";
        var session = sessionToken();
        if (session == unavailableComponentSession) return (null, denied);
        const string script = """
            getComponent = ({reportGroup}) => ({
                component: "JsonTree",
                props: { fights: reportGroup.fights.map(f => ({ id: f.id, start: f.startTime,
                    markers: f.worldMarkers.map(m => ({icon:m.icon, x:m.x, y:m.y, mapId:m.mapId,
                        startTime:m.startTime, endTime:m.endTime})) })) }
            });
            """;
        const string query = """
            query FightWaymarks($code:String!, $filter:ReportComponentFilter, $script:String!) {
                reportComponentData { evaluateScript(reportCode:$code, filter:$filter, contents:$script) { output error } }
            }
            """;
        try
        {
            var data = await CallAsync<JsonElement>(query, new Dictionary<string, object?>
            {
                ["code"] = code,
                ["filter"] = new { fightIDs = new[] { fight.Id } },
                ["script"] = script
            }, cancellation).ConfigureAwait(false);
            if (!data.TryGetProperty("reportComponentData", out var component) || component.ValueKind != JsonValueKind.Object ||
                !component.TryGetProperty("evaluateScript", out var evaluation) || evaluation.ValueKind != JsonValueKind.Object ||
                !evaluation.TryGetProperty("output", out var output)) return (null, "FFLogs did not return a saved waymark layout.");
            if (output.ValueKind == JsonValueKind.String)
                output = JsonSerializer.Deserialize<JsonElement>(output.GetString()!);
            if (output.ValueKind == JsonValueKind.Object && output.TryGetProperty("props", out var props) &&
                props.ValueKind == JsonValueKind.Object && props.TryGetProperty("fights", out var fights) && fights.ValueKind == JsonValueKind.Array)
                foreach (var item in fights.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var id) &&
                        id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out var n) && n == fight.Id &&
                        item.TryGetProperty("start", out var start) && start.ValueKind == JsonValueKind.Number && start.GetDouble() == fight.StartTime &&
                        item.TryGetProperty("markers", out var markers) && markers.ValueKind == JsonValueKind.Array)
                        return (markers.Deserialize<FflogsWaymark[]>(JsonOptions), null);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase))
        {
            unavailableComponentSession = session;
            return (null, denied);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            return (null, "The FFLogs waymark request failed.");
        }
        return (null, "FFLogs did not return a saved waymark layout.");
    }

    // Actorless marker events can fall between fights. Restrict the lookup to this pull
    // and its immediate lead-in so another encounter's placements never seed the replay.
    internal async Task<List<FflogsEvent>> FetchWaymarkChangesAsync(FflogsReportSummary report, FflogsFight fight, CancellationToken ct)
    {
        const string query = """
            query MarkerChanges($code:String!, $start:Float!, $end:Float!) {
              reportData { report(code:$code) {
                events(startTime:$start,endTime:$end,dataType:All,
                    filterExpression:"type in ('worldmarkerplaced','worldmarkerremoved','mapchange','zonechange')",
                    limit:10000) { data nextPageTimestamp }
              } }
            }
            """;
        var start = report.Fights.Where(f => f.Id != fight.Id && f.EndTime <= fight.StartTime)
            .Select(f => f.EndTime + 1).DefaultIfEmpty(0).Max();
        List<FflogsEvent> result = [];
        while (start <= fight.EndTime)
        {
            var data = await CallAsync<EventsPageData>(query, new Dictionary<string, object?>
            {
                ["code"] = report.Code,
                ["start"] = start,
                ["end"] = fight.EndTime
            }, ct, EventsCacheTtl(report, fight)).ConfigureAwait(false);
            var page = data.ReportData?.Report?.Events;
            if (page?.Data == null) throw new InvalidOperationException("FFLogs returned no waymark event page.");
            result.AddRange(page.Data);
            if (page.NextPageTimestamp is not { } next) break;
            if (page.Data.Count == 0 || next <= start || result.Count >= 100000)
                throw new InvalidOperationException("FFLogs returned an incomplete waymark history.");
            start = next;
        }
        return result;
    }

    private static string BuildRateLimitMessage()
    {
        return "Your FFLogs API limit was reached. Try again after your quota resets.";
    }

    private static string? FindParameter(string part, string name)
    {
        if (string.IsNullOrWhiteSpace(part))
        {
            return null;
        }

        foreach (var pair in part.TrimStart('?', '#').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pieces = pair.Split('=', 2);
            if (!string.Equals(Uri.UnescapeDataString(pieces[0]), name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return pieces.Length == 2 ? Uri.UnescapeDataString(pieces[1]) : string.Empty;
        }

        return null;
    }

    [GeneratedRegex("^(?:a:)?[a-zA-Z0-9]{16}$", RegexOptions.CultureInvariant)]
    private static partial Regex BareReportCodeRegex();

    [GeneratedRegex(@"(?:^|/)reports/((?:a:)?[a-zA-Z0-9]{16})(?:/|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReportPathRegex();

    private const string ReportQuery = """
        query ReportSummary($code: String!) {
          reportData { report(code: $code) {
            title startTime endTime zone { id name }
            fights { id name encounterID difficulty kill startTime endTime fightPercentage friendlyPlayers maps { id }
              phaseTransitions { id startTime } }
            masterData(translate: true) { abilities { gameID name } actors { id gameID name type subType petOwner } }
          } }
        }
        """;

    private const string EventsQuery = """
        query FightEvents($code: String!, $fightID: Int!, $dataType: EventDataType, $hostilityType: HostilityType,
          $startTime: Float!, $endTime: Float!, $includeResources: Boolean, $abilityID: Float, $filterExpression: String) {
          reportData { report(code: $code) {
            events(fightIDs: [$fightID], dataType: $dataType, hostilityType: $hostilityType, startTime: $startTime,
              endTime: $endTime, includeResources: $includeResources, abilityID: $abilityID,
              filterExpression: $filterExpression, limit: 10000) { data nextPageTimestamp }
          } }
        }
        """;

    private sealed class ApiResponse<T>
    {
        private T? data;

        public T? Data
        {
            get => data;
            init
            {
                data = value;
                HasData = true;
            }
        }

        public bool HasData { get; private set; }
        public string? Error { get; init; }
        public IReadOnlyList<ApiError>? Errors { get; init; }
    }

    private sealed class ApiError
    {
        public string Message { get; init; } = string.Empty;
    }

    private sealed class ReportSummaryData
    {
        public ReportDataContainer? ReportData { get; init; }
    }

    private sealed class ReportDataContainer
    {
        public RawReport? Report { get; init; }
    }

    private sealed class RawReport
    {
        public string Title { get; init; } = string.Empty;
        public double StartTime { get; init; }
        public double EndTime { get; init; }
        public FflogsZone? Zone { get; init; }
        public IReadOnlyList<FflogsFight>? Fights { get; init; }
        public RawMasterData? MasterData { get; init; }
        public RawEvents? Events { get; init; }
    }

    private sealed class RawMasterData
    {
        public IReadOnlyList<FflogsAbility>? Abilities { get; init; }
        public IReadOnlyList<FflogsActor>? Actors { get; init; }
    }

    private sealed class EventsPageData
    {
        public ReportDataContainer? ReportData { get; init; }
    }

    private sealed class RawEvents
    {
        public IReadOnlyList<FflogsEvent>? Data { get; init; }
        public double? NextPageTimestamp { get; init; }
    }
}
