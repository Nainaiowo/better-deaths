using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace BetterDeaths.WtfDig;

internal static class FflogsWaymarkReplay
{
    private readonly record struct Change(double At, int Map, int Icon, (float X, float Z)? Position, int Interval, bool End);
    private readonly record struct Placed(float X, float Z, int Interval);

    internal static List<ReplayWorldMarkerSnapshot> Build(DateTime origin, FflogsFight fight,
        IEnumerable<FflogsEvent> events, IReadOnlyList<FflogsWaymark>? layout)
    {
        List<Change> changes = [];
        var mapIds = fight.Maps.Select(m => m.Id).ToHashSet();
        int? currentMap = mapIds.Count == 1 ? mapIds.First() : null;
        var interval = 0;
        foreach (var mark in layout ?? [])
        {
            if (mark is null || mark.Icon is < 1 or > 8 || !AllowedMap(mark.MapId) ||
                mark.X is not { } x || mark.Y is not { } y || !Coordinates(x, y, out var position)) continue;
            var start = mark.StartTime ?? fight.StartTime;
            if (!double.IsFinite(start) || start > fight.EndTime ||
                mark.EndTime is { } end && (!double.IsFinite(end) || end <= fight.StartTime || end <= start)) continue;
            // Preserve the order of pre-pull placements; publish the resulting state at time zero.
            changes.Add(new(start, mark.MapId, mark.Icon, position, ++interval, false));
            if (mark.EndTime is { } removed && removed <= fight.EndTime)
                changes.Add(new(removed, mark.MapId, mark.Icon, null, interval, true));
        }
        // A zone boundary invalidates pre-pull placements even if the next instance uses the same map.
        var leadInBoundary = events.Where(e => e.Type == "zonechange" && e.Timestamp <= fight.StartTime)
            .Select(e => e.Timestamp).DefaultIfEmpty(double.NegativeInfinity).Max();
        foreach (var e in events)
        {
            if (e.Timestamp < leadInBoundary || e.Timestamp > fight.EndTime ||
                e.Timestamp >= fight.StartTime && e.Fight is > 0 && e.Fight != fight.Id ||
                e.Type is not ("worldmarkerplaced" or "worldmarkerremoved" or "mapchange")) continue;
            var map = Integer(e, "mapID") ?? Integer(e, "mapId");
            if (e.Timestamp < fight.StartTime && e.Type == "worldmarkerplaced" && (map is null or 0 || mapIds.Count == 0)) continue;
            if (map.HasValue && !AllowedMap(map.Value)) continue;
            if (e.Type == "mapchange")
            {
                if (map.HasValue) changes.Add(new(e.Timestamp, map.Value, 0, null, 0, false));
                continue;
            }
            if (Integer(e, "icon") is not int icon || icon is < 1 or > 8) continue;
            if (e.Type == "worldmarkerremoved") changes.Add(new(e.Timestamp, map ?? 0, icon, null, 0, false));
            else if (Number(e, "x") is { } x && Number(e, "y") is { } y && Coordinates(x, y, out var pos))
                changes.Add(new(e.Timestamp, map ?? 0, icon, pos, 0, false));
        }
        if (changes.Count == 0) return [];
        if (mapIds.Count == 0)
        {
            var reportedMaps = changes.Select(c => c.Map).Where(m => m != 0).Distinct().ToArray();
            if (reportedMaps.Length <= 1) currentMap = reportedMaps.FirstOrDefault();
        }
        var byMap = new Dictionary<(int, int), Placed>();
        var last = new (float X, float Z)?[8];
        List<ReplayWorldMarkerSnapshot> result = [];
        foreach (var group in changes.OrderBy(c => c.At).ThenByDescending(c => c.End).GroupBy(c => Math.Max(fight.StartTime, c.At)))
        {
            foreach (var c in group)
            {
                if (c.Icon == 0) { currentMap = c.Map; continue; }
                var map = c.Map == 0 ? currentMap : c.Map;
                if (map is null) continue;
                var key = (map.Value, c.Icon);
                if (c.Position is { } pos)
                {
                    // An event can repeat the placement from the saved layout. Keep its known removal time.
                    if (c.Interval != 0 || !byMap.TryGetValue(key, out var old) || pos != (old.X, old.Z))
                        byMap[key] = new(pos.X, pos.Z, c.Interval);
                }
                else if (!c.End || byMap.TryGetValue(key, out var placed) && placed.Interval == c.Interval)
                    byMap.Remove(key);
            }
            for (var i = 0; i < last.Length; i++)
            {
                (float X, float Z)? next = currentMap.HasValue && byMap.TryGetValue((currentMap.Value, i + 1), out var p)
                    ? (p.X, p.Z) : null;
                if (last[i] == next) continue;
                var xy = next ?? last[i]!.Value;
                result.Add(new(origin.AddMilliseconds(group.Key), (float)((group.Key - fight.StartTime) / 1000),
                    i, "ABCD1234"[i].ToString(), next.HasValue, xy.X, 0, xy.Z));
                last[i] = next;
            }
        }
        return result;

        bool AllowedMap(int map) => map == 0 || mapIds.Count == 0 || mapIds.Contains(map);
    }

    private static double? Number(FflogsEvent e, string name) =>
        e.AdditionalData?.TryGetValue(name, out var value) == true && value.ValueKind == JsonValueKind.Number &&
        value.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;

    private static int? Integer(FflogsEvent e, string name) =>
        e.AdditionalData?.TryGetValue(name, out var value) == true && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var number) ? number : null;

    private static bool Coordinates(double x, double y, out (float X, float Z) result)
    {
        result = ((float)(x / 100), (float)(y / 100));
        return float.IsFinite(result.X) && float.IsFinite(result.Z);
    }
}
