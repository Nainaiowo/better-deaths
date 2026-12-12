using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace BetterDeaths;

internal enum GcdOutcome { Casting, Confirmed, Interrupted, Unconfirmed }
internal readonly record struct GcdEvent(uint Id, bool Item, double Start, double End, GcdOutcome Outcome,
    ushort Sequence = 0, uint Packet = 0, bool InRaidBuffs = false, bool InPersonalBuffs = false, bool InHealingBuffs = false,
    bool SplitCasterBoost = false, GcdPetAction? Pet = null, bool InTincture = false)
{
    internal (string Name, uint Icon, bool Weave, bool Auto) Metadata(
        Func<uint, bool, (string Name, uint Icon, bool Weave, bool Auto)> lookup)
    {
        var raw = lookup(Id, Item);
        if (Pet == null) return raw;
        if (string.IsNullOrWhiteSpace(raw.Name) && Pet.Targets.Length == 0 && !Pet.Healing && !Pet.AppliedStatus)
            return default;
        var artwork = GcdPetAction.ArtworkAction(Id);
        var icon = artwork == Id ? raw.Icon : lookup(artwork, false).Icon;
        var name = !string.IsNullOrWhiteSpace(raw.Name) ? raw.Name : raw.Auto ? "Auto-attack" : $"Pet action {Id}";
        if (raw.Auto && icon is 0 or 405 or 784 or 786) icon = 101; // GeneralAction.Auto-attack
        return (name, icon == 0 ? 405u : icon, false, false);
    }
}

internal sealed class GcdTimelineHistory
{
    internal GcdTinctureHistory Tinctures { get; } = new();
    internal const int Capacity = 64;
    private readonly List<GcdEvent> events = new(Capacity);
    private uint actor, zone, job, observedCast;
    private double previousElapsed;
    private int pending = -1;
    private int revision;
    internal int Revision => Volatile.Read(ref revision);
    internal static double Now => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
    internal bool Tracks(uint id) => id != 0 && id == Volatile.Read(ref actor);

    private double lastPetAction = double.NegativeInfinity;
    internal bool HasRecentPetAction(double now, double seconds) => now - Volatile.Read(ref lastPetAction) <= seconds;
    internal bool TracksPet(uint owner, uint nameId, uint action, bool classifiedPet) =>
        Tracks(owner) && GcdPetAction.CanRecord(Volatile.Read(ref job), nameId, action, classifiedPet);

    internal void SetContext(uint id, uint territory, uint classJob)
    {
        lock (events)
        {
            if (actor == id && zone == territory && job == classJob) return;
            events.Clear();
            Tinctures.SetActor(id);
            Volatile.Write(ref lastPetAction, double.NegativeInfinity);
            Interlocked.Increment(ref revision);
            pending = -1;
            observedCast = 0;
            zone = territory;
            job = classJob;
            Volatile.Write(ref actor, id);
        }
    }

    internal void ObserveCast(uint id, uint action, double elapsed, double now)
    {
        lock (events)
        {
            if (!Tracks(id)) return;
            if (observedCast == action && (action == 0 || elapsed + .15 >= previousElapsed))
            {
                previousElapsed = elapsed;
                return;
            }
            observedCast = action;
            previousElapsed = elapsed;
            if (pending >= 0 && events[pending].Outcome == GcdOutcome.Casting)
            {
                events[pending] = events[pending] with { End = now, Outcome = GcdOutcome.Unconfirmed };
                Interlocked.Increment(ref revision);
            }
            if (action == 0) return;
            pending = -1;
            var start = now - Math.Clamp(elapsed, 0, 60);
            // A confirmation can arrive before the first framework sample of a short cast.
            for (var i = events.Count - 1; i >= 0; i--)
                if (events[i].Pet == null && !events[i].Item && events[i].Id == action && events[i].End >= start &&
                    events[i].Outcome is GcdOutcome.Confirmed or GcdOutcome.Interrupted) return;
            Add(new(action, false, start, now, GcdOutcome.Casting));
            pending = events.Count - 1;
        }
    }

    internal void Finish(uint id, uint action, bool item, double now, ushort sequence, uint packet, bool interrupted = false, bool inRaidBuffs = false, bool inPersonalBuffs = false, bool inHealingBuffs = false, bool splitHeal = false, bool inTincture = false)
    {
        if (!Tracks(id) || action == 0) return;
        lock (events)
        {
            if (!Tracks(id)) return;
            // The game emits Pneuma's party heal as a separate action, not a second button press.
            if (action == GcdHealingRules.PneumaHeal && !item && !interrupted)
            {
                for (var i = events.Count - 1; i >= 0; i--)
                {
                    var spell = events[i];
                    if (spell.Id != GcdHealingRules.Pneuma || spell.Item || spell.Outcome != GcdOutcome.Confirmed ||
                        now - spell.End is < 0 or > 2) continue;
                    if (GcdHealingRules.BoostedHeal(splitHeal, spell.SplitCasterBoost, inHealingBuffs) && !spell.InHealingBuffs)
                    {
                        events[i] = spell with { InHealingBuffs = true };
                        Interlocked.Increment(ref revision);
                    }
                    return;
                }
            }
            for (var i = events.Count - 1; i >= 0 && (sequence != 0 || packet != 0); i--)
            {
                var old = events[i];
                if (old.Pet == null && old.Id == action && old.Item == item && now - old.End <= 5 &&
                    (sequence != 0 && old.Sequence == sequence || packet != 0 && old.Packet == packet)) return;
            }
            var outcome = interrupted ? GcdOutcome.Interrupted : GcdOutcome.Confirmed;
            // An effect can arrive after the next cast starts. Only finish a matching unresolved cast.
            for (var i = events.Count - 1; !item && i >= 0; i--)
            {
                var old = events[i];
                if (old.Id != action || old.Item || !(old.Outcome == GcdOutcome.Casting ||
                    old.Outcome == GcdOutcome.Unconfirmed && now - old.End <= 1)) continue;
                events[i] = old with { End = now, Outcome = outcome, InTincture = !interrupted && inTincture, Sequence = sequence, Packet = packet, InRaidBuffs = !interrupted && inRaidBuffs, InPersonalBuffs = !interrupted && inPersonalBuffs, InHealingBuffs = !interrupted && inHealingBuffs, SplitCasterBoost = action == GcdHealingRules.Pneuma && !interrupted && splitHeal };
                if (pending == i) pending = -1;
                Interlocked.Increment(ref revision);
                return;
            }
            if (!interrupted || observedCast == 0)
                Add(new(action, item, now, now, outcome, sequence, packet, !interrupted && inRaidBuffs, !interrupted && inPersonalBuffs, !interrupted && inHealingBuffs, action == GcdHealingRules.Pneuma && !interrupted && splitHeal, InTincture: !item && !interrupted && inTincture));
        }
    }

    internal void FinishPet(uint owner, uint nameId, uint action, double now, uint packet,
        GcdPetAction pet, ushort sequence = 0, bool classifiedPet = true)
    {
        lock (events)
        {
            if (!TracksPet(owner, nameId, action, classifiedPet) || pet.Source == 0 || pet.Source == owner) return;
            Volatile.Write(ref lastPetAction, now);
            for (var i = events.Count - 1; (packet != 0 || sequence != 0) && i >= 0; i--)
            {
                var previous = events[i];
                if (previous.Id != action || previous.Pet?.Source != pet.Source || now - previous.End > 5) continue;
                var sameUse = packet != 0 && previous.Packet != 0
                    ? previous.Packet == packet
                    : sequence != 0 && previous.Sequence == sequence;
                if (!sameUse) continue;
                var merged = previous.Pet.MergeTargets(pet);
                if (!ReferenceEquals(merged, previous.Pet))
                {
                    events[i] = previous with { Pet = merged, InTincture = merged.InTincture, InRaidBuffs = merged.InRaidBuffs, InHealingBuffs = merged.BoostedHealing };
                    Interlocked.Increment(ref revision);
                }
                return;
            }
            // Pet actions have their own clock. They never resolve a player cast or acknowledge a weave.
            Add(new(action, false, now, now, GcdOutcome.Confirmed, sequence, packet,
                InRaidBuffs: pet.InRaidBuffs, InHealingBuffs: pet.BoostedHealing, Pet: pet, InTincture: pet.InTincture));
        }
    }

    private void Add(GcdEvent e)
    {
        if (events.Count == Capacity)
        {
            events.RemoveAt(0);
            if (pending >= 0) pending--;
        }
        events.Add(e);
        Interlocked.Increment(ref revision);
    }

    internal int CopyTo(Span<GcdEvent> destination)
    {
        lock (events)
        {
            var n = Math.Min(events.Count, destination.Length);
            for (var i = 0; i < n; i++) destination[i] = events[events.Count - n + i];
            return n;
        }
    }

    internal bool TryFindUse(ushort sequence, double at, out GcdEvent action)
    {
        lock (events)
        {
            for (var i = events.Count - 1; i >= 0; i--)
            {
                var e = events[i];
                // Acknowledgment can arrive after the first observed lock frame.
                if (sequence != 0 && e.Pet == null && e.Sequence == sequence && e.Outcome == GcdOutcome.Confirmed &&
                    Math.Abs(at - e.End) <= 3)
                {
                    action = e;
                    return true;
                }
            }
        }
        action = default;
        return false;
    }
}
