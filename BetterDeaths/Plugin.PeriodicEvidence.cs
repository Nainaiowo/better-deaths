namespace BetterDeaths;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BetterDeaths.DamageParsing;
using Dalamud.Game.ClientState.Objects.SubKinds;

public sealed partial class Plugin
{
    private readonly record struct EvidencePartyActor(uint EntityId, bool InPartyList, bool InObjectTable, uint Job, byte Level);
    private EvidencePartyActor[]? lastEvidenceParty;
    private DateTime nextEvidencePartySample;
    private uint lastEvidenceTerritory;

    private void ObserveEvidenceParty(DateTime now)
    {
        var watcher = damageParsingModule.Evidence;
        if (watcher is null || now < nextEvidencePartySample) return;
        nextEvidencePartySample = now.AddSeconds(1);
        try
        {
            var partyIds = PartyList.Select(member => member.EntityId).Where(id => id != 0).ToHashSet();
            var ids = new HashSet<uint>(partyIds);
            if (ObjectTable.LocalPlayer is { } local) ids.Add(local.EntityId);
            var actors = ids.Order().Select(id =>
            {
                var player = ObjectTable.SearchByEntityId(id) as IPlayerCharacter;
                return new EvidencePartyActor(id, partyIds.Contains(id), player is not null,
                    player?.ClassJob.RowId ?? 0, player?.Level ?? 0);
            }).ToArray();
            var territory = ClientState.TerritoryType;
            var changed = lastEvidenceParty is null || territory != lastEvidenceTerritory ||
                !actors.SequenceEqual(lastEvidenceParty);
            // Retain a periodic baseline in the pre-pull buffer even during a long unchanged roster.
            if (changed || now >= nextEvidencePartyBaseline)
            {
                watcher.Record("PartyPresenceSample", now, new { Territory = territory, Changed = changed, Actors = actors });
                nextEvidencePartyBaseline = now.AddSeconds(15);
            }
            lastEvidenceParty = actors;
            lastEvidenceTerritory = territory;
        }
        catch (Exception ex)
        {
            watcher.Record("PartyPresenceUnavailable", now, new { ErrorType = ex.GetType().Name });
        }
    }

    private DateTime nextEvidencePartyBaseline;

    internal string PeriodicEvidenceDirectory => Path.Combine(PluginInterface.ConfigDirectory.FullName, "periodic-evidence");

    private void RecordCaptureStartup(bool ready, Exception? error = null)
    {
        if (!Configuration.PeriodicEvidenceEnabled) return;
        try
        {
            var directory = Directory.CreateDirectory(PeriodicEvidenceDirectory);
            var path = Path.Combine(directory.FullName, "capture-startup.json");
            var record = new
            {
                SeenAtUtc = DateTime.UtcNow,
                ActionCaptureReady = ready,
                ActorControlReady = actorControlHookEnabled,
                ServerTimingReceiveEnabled,
                Build = typeof(Plugin).Module.ModuleVersionId,
                ErrorType = error?.GetBaseException().GetType().FullName,
            };
            var temp = Path.Combine(directory.FullName, $"startup-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(temp, JsonSerializer.Serialize(record));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not write the damage capture startup status.");
        }
    }
    internal string? PeriodicEvidenceLastError => damageParsingModule.Evidence?.LastError;

    internal void SetPeriodicEvidenceEnabled(bool enabled)
    {
        ConfigurePeriodicEvidence(enabled);
        Configuration.PeriodicEvidenceEnabled = enabled;
        if (enabled) RecordCaptureStartup(actionEffectHook?.IsEnabled == true);
        SaveConfiguration();
    }

    private void ConfigurePeriodicEvidence(bool enabled)
    {
        var previous = damageParsingModule.Evidence;
        if (enabled == (previous is not null)) return;
        var watcher = enabled ? new PeriodicEvidenceWatcher(PeriodicEvidenceDirectory,
            error => Log.Warning(error, "Could not write periodic damage evidence.")) : null;
        lastEvidenceParty = null;
        nextEvidencePartySample = default;
        nextEvidencePartyBaseline = default;
        damageParsingModule.AttachEvidence(watcher);
        previous?.Dispose();
    }

    private static void RecordEvidenceReceipt(PeriodicEvidenceWatcher watcher, object packet)
    {
        switch (packet)
        {
            case RawActorControlPacket p when p.Category is ActorControlDotCategory or ActorControlGainEffectCategory or ActorControlLoseEffectCategory or ActorControlUpdateEffectCategory:
                watcher.Record(p.Category == ActorControlDotCategory ? "RawTick" : "RawStatusControl", p.ServerFrameTiming?.SeenAtUtc ?? p.SeenAtUtc, new
                {
                    PacketSequence = p.Sequence,
                    p.DamageCaptureOrder,
                    TargetId = p.EntityId,
                    p.Category,
                    p.Param1,
                    p.Param2,
                    p.Param3,
                    p.Param4,
                    p.Param5,
                    p.Param6,
                    p.Param7,
                    p.Param8,
                    p.Param9,
                    CapturedAtUtc = p.SeenAtUtc,
                    ServerSeenAtUtc = p.ServerFrameTiming?.SeenAtUtc,
                    HasTargetSnapshot = p.TargetSnapshot is not null,
                    TargetSlots = p.Category == ActorControlDotCategory ? p.TargetSnapshot?.Statuses : null,
                });
                break;
            case RawActionEffectPacket p:
                watcher.Record("RawAction", p.ServerFrameTiming?.SeenAtUtc ?? p.SeenAtUtc, new
                {
                    PacketSequence = p.Sequence,
                    p.DamageCaptureOrder,
                    p.ActionSequence,
                    p.ActionId,
                    SourceId = p.CasterEntityId,
                    CapturedAtUtc = p.SeenAtUtc,
                    ServerSeenAtUtc = p.ServerFrameTiming?.SeenAtUtc,
                    HasSourceSnapshot = p.SourceSnapshot is not null,
                    Targets = p.Targets.Select(t => new
                    {
                        t.TargetIndex,
                        t.TargetId,
                        HasTargetSnapshot = t.TargetSnapshot is not null,
                        t.Effects,
                    }).ToArray(),
                });
                break;
            case RawEffectResultPacket p:
                watcher.Record("RawEffectResult", p.ServerFrameTiming?.SeenAtUtc ?? p.SeenAtUtc, new
                {
                    PacketSequence = p.Sequence,
                    p.DamageCaptureOrder,
                    p.RelatedActionSequence,
                    p.RelatedTargetIndex,
                    p.TargetId,
                    p.MessageRecipientId,
                    p.ActorId,
                    p.CurrentHp,
                    p.MaxHp,
                    p.ShieldPercent,
                    CapturedAtUtc = p.SeenAtUtc,
                    ServerSeenAtUtc = p.ServerFrameTiming?.SeenAtUtc,
                    TargetSlots = p.TargetSnapshot?.Statuses,
                    Statuses = p.Statuses.Select(s => new
                    {
                        s.EffectIndex,
                        s.EffectId,
                        s.SourceActorId,
                        s.StackCount,
                        s.Duration,
                        SourceSlots = s.SourceSnapshot?.Statuses
                    }).ToArray(),
                });
                break;
            case RawStatusTimingUpdate p:
                watcher.Record("RawStatusTiming", p.Timing.SeenAtUtc, new
                {
                    p.DamageCaptureOrder,
                    p.TargetId,
                    p.SourceId,
                    p.StatusId,
                    p.Slot,
                    p.Parameter,
                    p.Duration,
                    p.MissingInformation,
                    p.PreviousStatus,
                    CapturedAtUtc = p.SeenAtUtc,
                    ServerSeenAtUtc = p.Timing.SeenAtUtc,
                });
                break;
        }
    }
}
