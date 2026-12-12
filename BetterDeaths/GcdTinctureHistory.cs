using System;
using System.Collections.Generic;

namespace BetterDeaths;

internal readonly record struct GcdTinctureWindow(double Start, double End, uint Item, bool ObservedStart)
{
    internal bool Contains(double time) => Start <= time && time < End;
}

// Keep status and action packet times on the server clock. The HUD scrolls on the
// monotonic clock, anchored once when each application is received.
internal sealed class GcdTinctureHistory
{
    private readonly record struct Application(GcdTinctureWindow Window, DateTime? ServerStart, DateTime? ServerEnd, bool Closed);
    private readonly List<Application> applications = [];
    private uint actor, pendingItem;
    private double itemAt;
    private int revision;
    internal int Revision => System.Threading.Volatile.Read(ref revision);

    internal void SetActor(uint id)
    {
        lock (applications)
        {
            actor = id;
            applications.Clear();
            revision++;
            pendingItem = 0;
        }
    }

    internal void ObserveItem(uint id, uint item, double now)
    {
        lock (applications)
        {
            if (actor == 0 || id != actor) return;
            // Item references can include the action-type byte. Keep the HQ offset for the item-sheet lookup.
            if (item >> 24 == 2) item &= 0x00ffffff;
            pendingItem = item;
            itemAt = now;
            if (applications.Count == 0) return;
            var a = applications[^1];
            if (!a.Closed && now - a.Window.Start is >= 0 and <= 2)
            {
                applications[^1] = a with { Window = a.Window with { Item = item, ObservedStart = true } };
                revision++;
            }
        }
    }

    internal void Observe(uint id, double now, DateTime? server, float seconds, bool gain)
    {
        lock (applications)
        {
            if (actor == 0 || id != actor) return;
            var hasLast = applications.Count != 0;
            var last = hasLast ? applications[^1] : default;
            // Native samples fill gaps when server timing is unavailable. A sample
            // cannot shorten a server-timed window or reopen it after removal.
            if (hasLast && last.ServerStart.HasValue && !server.HasValue &&
                (now <= last.Window.End + 1 || !gain)) return;
            if (server < last.ServerStart) return;
            var at = hasLast && server.HasValue && last.ServerStart.HasValue
                ? last.Window.Start + (server.Value - last.ServerStart.Value).TotalSeconds : now;
            if (!gain)
            {
                if (hasLast && !last.Closed)
                {
                    applications[^1] = last with
                    {
                        Closed = true,
                        ServerEnd = server < last.ServerEnd ? server : last.ServerEnd,
                        Window = last.Window with { End = Math.Clamp(at, last.Window.Start, last.Window.End) }
                    };
                    revision++;
                }
                return;
            }
            if (!float.IsFinite(seconds) || seconds <= 0) return;
            if (hasLast && !last.Closed && at < last.Window.End)
            {
                if (!last.ServerStart.HasValue && server.HasValue)
                {
                    applications[^1] = new(last.Window with { End = now + seconds },
                        server.Value.AddSeconds(last.Window.Start - now), server.Value.AddSeconds(seconds), false);
                    revision++;
                }
                else if (server.HasValue && at + seconds > last.Window.End + 1)
                {
                    applications[^1] = last with
                    {
                        ServerEnd = server.Value.AddSeconds(seconds),
                        Window = last.Window with { End = at + seconds }
                    };
                    revision++;
                }
                return;
            }
            revision++;
            var item = now - itemAt is >= 0 and <= 2 ? pendingItem : 0;
            if (applications.Count == 8) applications.RemoveAt(0);
            applications.Add(new(new(now, now + seconds, item, item != 0 || seconds >= 29.5f), server, server?.AddSeconds(seconds), false));
        }
    }

    internal bool AtAction(uint id, DateTime? server, bool nativeActive)
    {
        lock (applications)
        {
            if (actor == 0 || id != actor) return false;
            if (!server.HasValue || applications.Count == 0) return nativeActive;
            for (var i = applications.Count - 1; i >= 0; i--)
            {
                var a = applications[i];
                if (a.ServerStart is not { } start) return nativeActive;
                if (server.Value >= start)
                    return server.Value < a.ServerEnd;
            }
            return false;
        }
    }

    internal void CopyVisible(List<GcdTinctureWindow> result, double now, double seconds)
    {
        lock (applications)
        {
            result.Clear();
            foreach (var a in applications)
                if (a.Window.Start <= now && a.Window.End > now - seconds && a.Window.End > a.Window.Start)
                    result.Add(a.Window);
        }
    }
}
