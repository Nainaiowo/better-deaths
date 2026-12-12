using BetterDeaths.Windows;
using ActionType = FFXIVClientStructs.FFXIV.Client.Game.ActionType;
using BetterDeaths.DamageParsing;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Command;
using Dalamud.Game.Chat;
using Dalamud.Game.NativeWrapper;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Statuses;
using Dalamud.Game.DutyState;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Hooking;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Shell;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LuminaAction = Lumina.Excel.Sheets.Action;

namespace BetterDeaths;

public sealed partial class Plugin
{
    private long nextDamageCaptureOrder = 1;
    private readonly List<PeriodicTargetDeathCheck> pendingTerminalTicks = [];

    private sealed record RawActionEffectPacket(
        long Sequence,
        DateTime SeenAtUtc,
        uint ActionSequence,
        uint CasterEntityId,
        string CasterName,
        uint ActionId,
        bool HasCasterPose,
        Vector3 CasterPosition,
        float CasterRotation,
        bool HasTargetPosition,
        Vector3 TargetPosition,
        RawCombatSnapshot? SourceSnapshot,
        IReadOnlyList<RawActionEffectTarget> Targets,
        IReadOnlyList<RawActorPoseSnapshot> ReplayPoses)
    {
        public byte ActionType { get; init; }

        public ushort SourceSequence { get; init; }

        public ushort SpellId { get; init; }

        public byte AnimationVariation { get; init; }

        public uint AnimationTargetEntityId { get; init; }

        public bool AllowAutomaticDamageEncounterStart { get; init; }

        public bool RequireMeterEligibleDamageForStart { get; init; }

        public bool CaptureForReview { get; init; }

        public bool CaptureForDamageParsing { get; init; }

        public long DamageCaptureOrder { get; init; }

        public ServerFrameTimestampCapture? ServerFrameTiming { get; init; }
    }

    private sealed record RawActionEffectTarget(
        int TargetIndex,
        RawTargetId TargetId,
        RawCombatSnapshot? TargetSnapshot,
        IReadOnlyList<RawActionEffectSlot> Effects);

    private sealed record RawTargetId(ulong Id, uint ObjectId);

    private sealed record RawCombatSnapshot(
        uint CurrentHp,
        uint ShieldHp,
        uint MaxHp,
        IReadOnlyList<RawStatusSnapshot> Statuses)
    {
        public int StatusSlotCount { get; init; }
    }

    private sealed record RawActorPoseSnapshot(
        DateTime SeenAtUtc,
        long PacketSequence,
        uint ActionSequence,
        int TargetIndex,
        ReplayPositionSampleSource SampleSource,
        uint EntityId,
        string ActorName,
        ReplayActorKind ActorKind,
        int PartyIndex,
        uint ClassJobId,
        string ClassJobName,
        Vector3 Position,
        float Rotation,
        uint CurrentHp,
        uint ShieldHp,
        uint MaxHp,
        bool IsDead,
        bool IsTargetable,
        float HitboxRadius = 0,
        uint BattleNpcBaseId = 0);

    private sealed record RawStatusSnapshot(
        uint StatusId,
        uint SourceId,
        ushort StackCount,
        float RemainingTime) : IDamageStatusIdentity
    {
        public byte? StatusSlot { get; init; }
    }

    private sealed record RawActionEffectSlot(
        int EffectIndex,
        byte Type,
        uint Param0,
        uint Param1,
        uint Param3,
        uint Param4,
        uint Value)
    {
        public uint Param2 { get; init; }
    }

    private sealed record RawCombatLogMessage(
        long Sequence,
        DateTime SeenAtUtc,
        uint LogMessageId,
        string SourceName,
        bool SourceIsPlayer,
        string TargetName,
        bool TargetIsPlayer,
        string ActionName,
        uint Amount);

    private sealed record RawEffectResultPacket(
        long Sequence,
        DateTime SeenAtUtc,
        uint TargetId,
        uint RelatedActionSequence,
        uint ActorId,
        uint CurrentHp,
        uint MaxHp,
        ushort CurrentMp,
        byte ShieldPercent,
        byte EffectCount,
        byte IsReplay,
        IReadOnlyList<RawEffectResultStatus> Statuses)
    {
        public uint MessageRecipientId { get; init; }

        public byte RelatedTargetIndex { get; init; }

        public bool CaptureForReview { get; init; }

        public bool CaptureForDamageParsing { get; init; }

        public long DamageCaptureOrder { get; init; }

        public ServerFrameTimestampCapture? ServerFrameTiming { get; init; }

        public RawCombatSnapshot? TargetSnapshot { get; init; }
    }

    private sealed record RawEffectResultStatus(
        byte EffectIndex,
        ushort EffectId,
        ushort StackCount,
        float Duration,
        uint SourceActorId)
    {
        public RawCombatSnapshot? SourceSnapshot { get; init; }
    }

    private sealed record RawActorControlPacket(
        long Sequence,
        DateTime SeenAtUtc,
        uint EntityId,
        uint Category,
        uint Param1,
        uint Param2,
        uint Param3,
        uint Param4,
        uint Param5,
        uint Param6,
        uint Param7,
        uint Param8,
        ulong TargetId,
        byte Param9,
        RawCombatSnapshot? TargetSnapshot,
        RawCombatSnapshot? SourceSnapshot)
    {
        public RawDeathTargetIdentity? DeathTargetIdentity { get; init; }

        public PeriodicTargetDeathCheck? TerminalTick { get; init; }

        public bool AllowAutomaticDamageEncounterStart { get; init; }

        public bool CaptureForReview { get; init; }

        public bool CaptureForDamageParsing { get; init; }

        public long DamageCaptureOrder { get; init; }

        public ServerFrameTimestampCapture? ServerFrameTiming { get; init; }
    }

    private sealed record RawDeathTargetIdentity(
        string MemberName,
        ulong ContentId,
        uint EntityId,
        uint CurrentHp,
        uint MaxHp,
        string Basis);

    private sealed record RawMapEffectPacket(
        long Sequence,
        DateTime SeenAtUtc,
        uint Index,
        ushort StateLow,
        ushort StateHigh);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private unsafe struct EffectResultPacket
    {
        public uint Unknown1;
        public uint RelatedActionSequence;
        public uint ActorId;
        public uint CurrentHp;
        public uint MaxHp;
        public ushort CurrentMp;
        public byte RelatedTargetIndex;
        public byte ClassJob;
        public byte DamageShield;
        public byte EffectCount;
        public ushort Unknown6;
        public fixed byte Effects[64];
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct EffectResultStatusEntry
    {
        public byte EffectIndex;
        public byte Unknown1;
        public ushort EffectId;
        public ushort StackCount;
        public ushort Unknown3;
        public float Duration;
        public uint SourceActorId;
    }

    private delegate void ProcessPacketEffectResultDelegate(uint targetId, IntPtr actionIntegrityData, byte isReplay);

    private delegate void ProcessPacketActorControlDelegate(
        uint entityId,
        uint category,
        uint param1,
        uint param2,
        uint param3,
        uint param4,
        uint param5,
        uint param6,
        uint param7,
        uint param8,
        ulong targetId,
        byte param9);

    private unsafe void OnReceiveActionEffect(
        uint casterEntityId,
        Character* casterPtr,
        Vector3* targetPos,
        ActionEffectHandler.Header* header,
        ActionEffectHandler.TargetEffects* effects,
        GameObjectId* targetEntityIds)
    {
        if (GcdHistory.Tracks(casterEntityId) && header != null &&
            header->ActionType is (byte)ActionType.Action or (byte)ActionType.Item)
        {
            var now = GcdTimelineHistory.Now;
            var inBuffs = false;
            var green = false;
            var splitHeal = false;
            var personal = false;
            var tincture = false;
            if (header->ActionType == (byte)ActionType.Item && effects != null && targetEntityIds != null)
                for (var i = 0; i < Math.Min((int)header->NumTargets, MaxActionEffectTargets); i++)
                    if (GetEntityIdFromRawTargetId(targetEntityIds[i]) == casterEntityId &&
                        GcdStatusReader.AppliesTincture(effects[i].Effects))
                    {
                        GcdHistory.Tinctures.ObserveItem(casterEntityId, header->ActionId, now);
                        break;
                    }
            if (header->ActionType == (byte)ActionType.Action)
            {
                try { (inBuffs, green, splitHeal) = GcdUseBorders(casterEntityId, casterPtr, header->ActionId, effects, targetEntityIds, header->NumTargets); }
                catch (Exception ex) { Log.Debug(ex, "Could not read GCD damage and healing highlights."); }
                try
                {
                    var remaining = casterPtr != null && casterPtr->EntityId == casterEntityId
                        ? GcdStatusReader.TinctureSeconds(casterPtr->GetStatusManager(), casterPtr) : 0;
                    if (remaining > 0)
                        GcdHistory.Tinctures.Observe(casterEntityId, now, null, remaining, gain: true);
                    tincture = GcdHistory.Tinctures.AtAction(casterEntityId, CurrentServerFrameTiming?.SeenAtUtc, remaining > 0);
                    personal = GcdUseHasPersonalBuff(casterEntityId, casterPtr, header->ActionId, now,
                        effects, targetEntityIds, header->NumTargets);
                    if (header->ActionId == 25800 && gcdBuffContext.Player == casterEntityId)
                        aetherchargeUntil = now + 15;
                }
                catch (Exception ex) { Log.Debug(ex, "Could not read personal buffs for a GCD history action."); }
            }
            GcdHistory.Finish(casterEntityId, header->ActionId, header->ActionType == (byte)ActionType.Item,
                now, header->SourceSequence, header->GlobalSequence, inRaidBuffs: inBuffs, inPersonalBuffs: personal, inHealingBuffs: green, splitHeal: splitHeal, inTincture: tincture);
        }
        else if (header != null && header->ActionType != (byte)ActionType.Item)
        {
            try { RecordPetAction(casterEntityId, casterPtr, header, effects, targetEntityIds); }
            catch (Exception ex) { Log.Debug(ex, "Could not capture a pet timeline action."); }
        }

        try
        {
            CapturePartyCooldownAction(casterEntityId, header, effects, targetEntityIds);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Could not capture a party cooldown use.");
        }

        try
        {
            EnqueueRawActionEffects(casterEntityId, targetPos, header, effects, targetEntityIds);
        }
        catch (Exception ex)
        {
            damageParsingModule.Evidence?.Record("InputLoss", DateTime.UtcNow, new { Stream = "Action", Reason = ex.GetType().Name, Count = 1 });
            Log.Debug(ex, "Could not process Better Deaths action effect.");
        }

        actionEffectHook?.Original(casterEntityId, casterPtr, targetPos, header, effects, targetEntityIds);
    }

    private unsafe void OnProcessPacketEffectResult(uint targetId, IntPtr actionIntegrityData, byte isReplay)
    {
        if (!ProcessTemperaResult(targetId, actionIntegrityData, isReplay))
            effectResultHook?.Original(targetId, actionIntegrityData, isReplay);

        try
        {
            EnqueueRawEffectResult(targetId, actionIntegrityData, isReplay);
        }
        catch (Exception ex)
        {
            damageParsingModule.Evidence?.Record("InputLoss", DateTime.UtcNow, new { Stream = "EffectResult", Reason = ex.GetType().Name, Count = 1 });
            Log.Debug(ex, "Could not process Better Deaths EffectResult packet.");
        }
    }

    private unsafe void OnProcessMapEffect(FFXIVClientStructs.FFXIV.Client.Game.InstanceContent.ContentDirector* director, uint index, ushort stateLow, ushort stateHigh)
    {
        mapEffectHook!.Original(director, index, stateLow, stateHigh);

        try
        {
            EnqueueRawMapEffect(index, stateLow, stateHigh);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Could not process Better Deaths MapEffect packet.");
        }

    }

    private void OnProcessPacketActorControl(
        uint entityId,
        uint category,
        uint param1,
        uint param2,
        uint param3,
        uint param4,
        uint param5,
        uint param6,
        uint param7,
        uint param8,
        ulong targetId,
        byte param9)
    {
        RawDeathTargetIdentity? deathTargetIdentity = null;
        if (category == 15 && GcdHistory.Tracks(entityId))
            GcdHistory.Finish(entityId, param3, false, GcdTimelineHistory.Now, 0, 0, interrupted: true);
        if (category == ActorControlLoseEffectCategory)
            CaptureTemperaLoss(entityId, param1, param3);
        if (category == ActorControlDeathCategory)
        {
            CapturePartyCooldownDeath(entityId);
            try
            {
                deathTargetIdentity = CaptureRawDeathTargetIdentity(entityId);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Could not verify Better Deaths death-notice target.");
            }
        }

        var previousMissingInformation = statusTimingMissingInformation;
        statusTimingMissingInformation = category == ActorControlUpdateEffectCategory;
        try
        {
            actorControlHook?.Original(entityId, category, param1, param2, param3, param4, param5, param6, param7, param8, targetId, param9);
        }
        finally
        {
            statusTimingMissingInformation = previousMissingInformation;
        }

        try
        {
            EnqueueRawActorControl(entityId, category, param1, param2, param3, param4, param5, param6, param7, param8,
                targetId, param9, deathTargetIdentity);
        }
        catch (Exception ex)
        {
            damageParsingModule.Evidence?.Record("InputLoss", DateTime.UtcNow, new { Stream = "ActorControl", Reason = ex.GetType().Name, Count = 1 });
            Log.Debug(ex, "Could not process Better Deaths ActorControl packet.");
        }
    }

    private void EnqueueRawActorControl(
        uint entityId,
        uint category,
        uint param1,
        uint param2,
        uint param3,
        uint param4,
        uint param5,
        uint param6,
        uint param7,
        uint param8,
        ulong targetId,
        byte param9,
        RawDeathTargetIdentity? deathTargetIdentity)
    {
        var now = DateTime.UtcNow;
        var captureForReview = ShouldAcceptRawCombatCapture(now);
        var captureForDamageParsing = ShouldAcceptDamageParserCapture(now) &&
            (category is ActorControlGainEffectCategory or
                ActorControlLoseEffectCategory or
                ActorControlUpdateEffectCategory or
                ActorControlDotCategory ||
             category == ActorControlDeathCategory && IsOverworldDamageCaptureEnabled());
        if (category == ActorControlDotCategory)
            damageParsingModule.Evidence?.Record("TickCallback", now, new
            {
                TargetId = entityId,
                RawStatusId = param1,
                Amount = param2,
                RawSourceId = param3,
                ServerSeenAtUtc = CurrentServerFrameTiming?.SeenAtUtc,
                CaptureForDamageParsing = captureForDamageParsing,
                CaptureForReview = captureForReview,
            });
        if (!captureForReview && !captureForDamageParsing)
        {
            return;
        }

        var shouldCaptureSnapshots = category is ActorControlDeathCategory or
            ActorControlGainEffectCategory or
            ActorControlLoseEffectCategory or
            ActorControlUpdateEffectCategory or
            ActorControlTargetIconCategory or
            ActorControlHotCategory or
            ActorControlDotCategory;
        var damageStatusCategory = category is ActorControlGainEffectCategory or
            ActorControlLoseEffectCategory or
            ActorControlUpdateEffectCategory;
        var damageSnapshotCategory = damageStatusCategory || category == ActorControlDotCategory;
        var targetSnapshot = captureForReview && shouldCaptureSnapshots
            ? CaptureRawCombatSnapshot(entityId, playerOnly: true)
            : null;
        if (targetSnapshot is null && captureForDamageParsing && damageSnapshotCategory)
        {
            targetSnapshot = CaptureRawCombatSnapshot(entityId);
        }

        var sourceEntityId = category switch
        {
            ActorControlHotCategory or ActorControlDotCategory => NormalizeActorEntityId(param3),
            ActorControlGainEffectCategory or ActorControlLoseEffectCategory => NormalizeActorEntityId(param3),
            ActorControlUpdateEffectCategory => DamageStatusIdentityPolicy.TryResolve(
                targetSnapshot?.Statuses, param2, 0, false, out var updateSource, out _)
                    ? updateSource : 0,
            _ => 0u,
        };
        var sourceSnapshot = captureForReview &&
            (category is ActorControlHotCategory or ActorControlDotCategory) &&
            sourceEntityId != 0
                ? CaptureRawCombatSnapshot(sourceEntityId)
                : captureForDamageParsing && damageStatusCategory && sourceEntityId != 0
                    ? CaptureRawCombatSnapshot(sourceEntityId, relevantDamageStatusesOnly: true)
                    : null;

        PeriodicTargetDeathCheck? terminal = null;
        if (captureForDamageParsing && category == ActorControlDotCategory && param1 == 0 && param2 > 0 &&
            entityId is >= 0x40000000 and < 0x50000000 && targetSnapshot is { CurrentHp: 0, MaxHp: > 0 } &&
            CurrentServerFrameTiming is { } received)
        {
            terminal = pendingTerminalTicks.Find(check => check.TargetId == entityId &&
                check.MaxHp == targetSnapshot.MaxHp && check.ServerTime == received.SeenAtUtc);
            if (terminal is null && pendingTerminalTicks.Count < MaxRawActorControlPackets)
            {
                terminal = new(entityId, targetSnapshot.MaxHp, received.SeenAtUtc);
                pendingTerminalTicks.Add(terminal);
            }
        }

        var packet = new RawActorControlPacket(
            GetNextRawActorControlSequence(),
            now,
            entityId,
            category,
            param1,
            param2,
            param3,
            param4,
            param5,
            param6,
            param7,
            param8,
            targetId,
            param9,
            targetSnapshot,
            sourceSnapshot)
        {
            DeathTargetIdentity = captureForReview ? deathTargetIdentity : null,
            TerminalTick = terminal,
            AllowAutomaticDamageEncounterStart = IsOverworldDamageCaptureEnabled(),
            CaptureForReview = captureForReview,
            CaptureForDamageParsing = captureForDamageParsing,
            ServerFrameTiming = captureForDamageParsing ? CurrentServerFrameTiming : null,
        };
        EnqueueRawActorControlPacket(packet);
    }

    private RawDeathTargetIdentity? CaptureRawDeathTargetIdentity(uint entityId)
    {
        if (entityId == 0 || entityId == InvalidActorEntityId)
        {
            return null;
        }

        foreach (var partyMember in PartyList)
        {
            if (partyMember.EntityId != entityId)
            {
                continue;
            }

            if (!Configuration.CapturePartyDeaths)
            {
                return null;
            }

            var gameObject = partyMember.GameObject;
            if (gameObject is not null &&
                !DeathDetectionPolicy.IsMatchingPlayerWorldObject(
                    entityId,
                    partyMember.Name.TextValue,
                    gameObject is Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter,
                    gameObject.EntityId,
                    gameObject.Name.TextValue))
            {
                break;
            }

            var name = partyMember.Name.TextValue;
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            return new RawDeathTargetIdentity(
                name,
                partyMember.ContentId,
                entityId,
                partyMember.CurrentHP,
                partyMember.MaxHP,
                gameObject is null ? "PL" : "PO");
        }

        var player = ObjectTable.SearchByEntityId(entityId) as Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter;
        if (player is null || player.EntityId != entityId)
        {
            return null;
        }

        var isLocalPlayer = ObjectTable.LocalPlayer?.EntityId == entityId;
        if ((!isLocalPlayer && !Configuration.CaptureOtherDeaths) ||
            (isLocalPlayer && !Configuration.CapturePartyDeaths) ||
            string.IsNullOrWhiteSpace(player.Name.TextValue))
        {
            return null;
        }

        return new RawDeathTargetIdentity(
            player.Name.TextValue,
            0,
            entityId,
            player.CurrentHp,
            player.MaxHp,
            isLocalPlayer ? "LO" : "OO");
    }

    private unsafe void OnBasicEffectResult(uint targetId, IntPtr data, byte replay)
    {
        basicEffectResultHook!.Original(targetId, data, replay);
        try
        {
            var now = DateTime.UtcNow;
            if (data == IntPtr.Zero || !ShouldAcceptDamageParserCapture(now))
                return;

            var payload = (byte*)data;
            var count = payload[0];
            if (count > 64) return;
            for (var i = 0; i < count; i++)
            {
                // Basic EffectResult has a four-byte header and 16-byte entries.
                var entry = (uint*)(payload + 4 + 16 * i);
                var recipient = DamageStatusIdentityPolicy.EffectResultRecipient(targetId, entry[1]);
                EnqueueRawEffectResultPacket(new RawEffectResultPacket(GetNextRawEffectResultSequence(),
                    now, recipient, entry[0], entry[1], entry[2], 0, 0, 0, 0, replay, [])
                {
                    MessageRecipientId = targetId,
                    RelatedTargetIndex = ((byte*)entry)[12],
                    CaptureForDamageParsing = true,
                    ServerFrameTiming = CurrentServerFrameTiming,
                });
            }
        }
        catch (Exception ex)
        {
            damageParsingModule.Evidence?.Record("InputLoss", DateTime.UtcNow, new { Stream = "BasicEffectResult", Reason = ex.GetType().Name, Count = 1 });
            Log.Debug(ex, "Could not capture basic damage confirmations.");
        }
    }

    private unsafe void EnqueueRawEffectResult(uint targetId, IntPtr actionIntegrityData, byte isReplay)
    {
        var now = DateTime.UtcNow;
        var captureForReview = ShouldAcceptRawCombatCapture(now);
        var captureForDamageParsing = ShouldAcceptDamageParserCapture(now);
        if ((!captureForReview && !captureForDamageParsing) ||
            actionIntegrityData == IntPtr.Zero)
        {
            return;
        }

        var count = *(byte*)actionIntegrityData;
        if (count > 16) return;
        for (var i = 0; i < count; i++)
        {
            // The existing view includes the four-byte header before each entry.
            var packet = (EffectResultPacket*)((byte*)actionIntegrityData + i * (sizeof(EffectResultPacket) - 4));
            EnqueueFullEffectResult(targetId, packet, isReplay, now, captureForReview && i == 0, captureForDamageParsing);
        }
    }

    private unsafe void EnqueueFullEffectResult(uint messageRecipient, EffectResultPacket* packet, byte isReplay,
        DateTime now, bool captureForReview, bool captureForDamageParsing)
    {
        var targetId = DamageStatusIdentityPolicy.EffectResultRecipient(messageRecipient, packet->ActorId);
        var effectCount = Math.Min(packet->EffectCount, (byte)MaxEffectResultEntries);
        var statuses = new List<RawEffectResultStatus>(effectCount);
        var snapshots = captureForDamageParsing && effectCount > 0
            ? new Dictionary<uint, RawCombatSnapshot?>() : null;
        RawCombatSnapshot? CaptureStatusSnapshot(uint actorId)
        {
            actorId = NormalizeActorEntityId(actorId);
            if (snapshots is null || actorId == 0)
                return null;
            if (!snapshots.TryGetValue(actorId, out var snapshot))
            {
                snapshot = CaptureRawCombatSnapshot(actorId, relevantDamageStatusesOnly: true);
                snapshots[actorId] = snapshot;
            }
            return snapshot;
        }
        var effects = (EffectResultStatusEntry*)packet->Effects;
        for (var i = 0; i < effectCount; i++)
        {
            var effect = effects[i];
            if (effect.EffectId == 0)
            {
                continue;
            }

            statuses.Add(new RawEffectResultStatus(
                effect.EffectIndex,
                effect.EffectId,
                effect.StackCount,
                effect.Duration,
                effect.SourceActorId)
            {
                SourceSnapshot = CaptureStatusSnapshot(effect.SourceActorId),
            });
        }

        var rawPacket = new RawEffectResultPacket(
            GetNextRawEffectResultSequence(),
            now,
            targetId,
            packet->RelatedActionSequence,
            packet->ActorId,
            packet->CurrentHp,
            packet->MaxHp,
            packet->CurrentMp,
            packet->DamageShield,
            packet->EffectCount,
            isReplay,
            statuses)
        {
            MessageRecipientId = messageRecipient,
            RelatedTargetIndex = packet->RelatedTargetIndex,
            CaptureForReview = captureForReview,
            CaptureForDamageParsing = captureForDamageParsing,
            ServerFrameTiming = captureForDamageParsing ? CurrentServerFrameTiming : null,
            TargetSnapshot = statuses.Count > 0 ? CaptureStatusSnapshot(targetId) : null,
        };
        EnqueueRawEffectResultPacket(rawPacket);
    }

    private void EnqueueRawMapEffect(uint index, ushort stateLow, ushort stateHigh)
    {
        var now = DateTime.UtcNow;
        if (!ShouldAcceptRawCombatCapture(now))
        {
            return;
        }

        EnqueueRawMapEffectPacket(new RawMapEffectPacket(
            GetNextRawMapEffectSequence(),
            now,
            index,
            stateLow,
            stateHigh));
    }

    private unsafe void EnqueueRawActionEffects(
        uint casterEntityId,
        Vector3* targetPos,
        ActionEffectHandler.Header* header,
        ActionEffectHandler.TargetEffects* effects,
        GameObjectId* targetEntityIds)
    {
        var now = DateTime.UtcNow;
        var captureForReview = ShouldAcceptRawCombatCapture(now);
        var captureForDamageParsing = ShouldAcceptDamageParserCapture(now);
        if ((!captureForReview && !captureForDamageParsing) ||
            header is null ||
            effects is null ||
            targetEntityIds is null ||
            header->NumTargets == 0)
        {
            return;
        }

        var sequence = GetNextRawActionEffectSequence();
        RawCombatSnapshot? sourceSnapshot = captureForReview
            ? CaptureRawCombatSnapshot(casterEntityId)
            : captureForDamageParsing
                ? CaptureRawCombatSnapshot(casterEntityId, relevantDamageStatusesOnly: true)
                : null;
        var replayPoses = new List<RawActorPoseSnapshot>();
        var replayPoseKeys = new HashSet<string>(StringComparer.Ordinal);
        if (captureForReview)
        {
            AddRawActorPoseSnapshot(
                replayPoses,
                replayPoseKeys,
                casterEntityId,
                now,
                sequence,
                header->GlobalSequence,
                -1,
                ReplayPositionSampleSource.ActionEffectSource);
        }
        var targetCount = Math.Min((int)header->NumTargets, MaxActionEffectTargets);
        var targets = new List<RawActionEffectTarget>(targetCount);
        for (var targetIndex = 0; targetIndex < targetCount; targetIndex++)
        {
            var rawEffects = new List<RawActionEffectSlot>(8);
            for (var effectIndex = 0; effectIndex < 8; effectIndex++)
            {
                ref var effect = ref effects[targetIndex].Effects[effectIndex];
                if (effect.Type == (byte)ActionEffectKind.Nothing)
                {
                    continue;
                }

                rawEffects.Add(new RawActionEffectSlot(
                    effectIndex,
                    (byte)effect.Type,
                    (uint)effect.Param0,
                    (uint)effect.Param1,
                    (uint)effect.Param3,
                    (uint)effect.Param4,
                    (uint)effect.Value)
                {
                    Param2 = effect.Param2,
                });
            }

            if (rawEffects.Count == 0)
            {
                continue;
            }

            var targetId = targetEntityIds[targetIndex];
            if (captureForReview)
            {
                AddRawActorPoseSnapshot(
                    replayPoses,
                    replayPoseKeys,
                    GetEntityIdFromRawTargetId(targetId),
                    now,
                    sequence,
                    header->GlobalSequence,
                    targetIndex,
                    ReplayPositionSampleSource.ActionEffectTarget);
            }

            var targetSnapshot = captureForReview
                ? CaptureRawCombatSnapshot(targetId, playerOnly: true)
                : null;
            if (targetSnapshot is null && captureForDamageParsing)
            {
                targetSnapshot = CaptureRawCombatSnapshot(targetId, relevantDamageStatusesOnly: true);
            }

            targets.Add(new RawActionEffectTarget(
                targetIndex,
                new RawTargetId(targetId.Id, targetId.ObjectId),
                targetSnapshot,
                rawEffects));
        }

        if (targets.Count == 0)
        {
            return;
        }

        if (captureForDamageParsing &&
            !captureForReview &&
            targets.Any(target => target.Effects.Any(effect => effect.Type is 14 or 15)))
        {
            // Periodic attribution uses the complete source status set as its snapshot profile.
            sourceSnapshot = CaptureRawCombatSnapshot(casterEntityId);
        }

        var capturedTargetPosition = targetPos is null ? Vector3.Zero : *targetPos;
        var hasTargetPosition = targetPos is not null && IsUsableReplayPosition(capturedTargetPosition);
        var hasCasterPose = false;
        var casterPosition = Vector3.Zero;
        var casterRotation = 0.0f;
        if (captureForReview &&
            IsDmuReplayCaptureContext() &&
            IsDmuCasterPoseReplayAction(header->ActionId) &&
            TryGetReplayObjectPose(casterEntityId, out var capturedCasterPosition, out var capturedCasterRotation, out _))
        {
            hasCasterPose = true;
            casterPosition = capturedCasterPosition;
            casterRotation = capturedCasterRotation;
        }

        var packet = new RawActionEffectPacket(
            sequence,
            now,
            header->GlobalSequence,
            casterEntityId,
            GetEntityDisplayName(casterEntityId),
            header->ActionId,
            hasCasterPose,
            casterPosition,
            casterRotation,
            hasTargetPosition,
            capturedTargetPosition,
            sourceSnapshot,
            targets,
            replayPoses)
        {
            ActionType = header->ActionType,
            SourceSequence = header->SourceSequence,
            SpellId = header->SpellId,
            AnimationVariation = header->AnimationVariation,
            AnimationTargetEntityId = GetEntityId(header->AnimationTargetId),
            AllowAutomaticDamageEncounterStart = CaptureTimingPolicy.ShouldStartDamageEncounterFromAction(
                captureForDamageParsing, IsDutyCaptureActive(), IsOverworldDamageCaptureEnabled()),
            RequireMeterEligibleDamageForStart = IsDutyCaptureActive(),
            CaptureForReview = captureForReview,
            CaptureForDamageParsing = captureForDamageParsing,
            ServerFrameTiming = captureForDamageParsing ? CurrentServerFrameTiming : null,
        };
        if (captureForDamageParsing)
        {
            Interlocked.Increment(ref timingActionCallbacks);
            if (packet.ServerFrameTiming is null)
                Interlocked.Increment(ref timingActionsWithoutTimestamp);
        }
        EnqueueRawActionEffectPacket(packet);
    }

    private void AddRawActorPoseSnapshot(
        List<RawActorPoseSnapshot> replayPoses,
        HashSet<string> replayPoseKeys,
        uint entityId,
        DateTime seenAtUtc,
        long packetSequence,
        uint actionSequence,
        int targetIndex,
        ReplayPositionSampleSource sampleSource)
    {
        if (entityId == 0 ||
            entityId == InvalidActorEntityId ||
            !replayPoseKeys.Add($"{sampleSource}:{entityId:X8}"))
        {
            return;
        }

        if (TryCaptureRawActorPoseSnapshot(
                entityId,
                seenAtUtc,
                packetSequence,
                actionSequence,
                targetIndex,
                sampleSource,
                out var pose))
        {
            replayPoses.Add(pose);
        }
    }

    private bool TryCaptureRawActorPoseSnapshot(
        uint entityId,
        DateTime seenAtUtc,
        long packetSequence,
        uint actionSequence,
        int targetIndex,
        ReplayPositionSampleSource sampleSource,
        out RawActorPoseSnapshot snapshot)
    {
        snapshot = default!;
        try
        {
            var gameObject = ObjectTable.SearchByEntityId(entityId);
            if (gameObject is Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter player)
            {
                var member = FindCurrentMemberByEntityId(player.EntityId);
                var classJobId = member?.ClassJobId ?? player.ClassJob.RowId;
                var maxHp = player.MaxHp;
                snapshot = new RawActorPoseSnapshot(
                    seenAtUtc,
                    packetSequence,
                    actionSequence,
                    targetIndex,
                    sampleSource,
                    player.EntityId,
                    member?.MemberName ?? player.Name.TextValue,
                    ReplayActorKind.Player,
                    member?.PartyIndex ?? 1000 + player.ObjectIndex,
                    classJobId,
                    member?.ClassJobName ?? GetClassJobName(classJobId),
                    player.Position,
                    player.Rotation,
                    player.CurrentHp,
                    CalculateShieldHp(player, maxHp),
                    maxHp,
                    player.IsDead || player.CurrentHp == 0,
                    true);
                return IsUsableReplayPosition(player.Position);
            }

            if (gameObject is Dalamud.Game.ClientState.Objects.Types.IBattleNpc battleNpc)
            {
                snapshot = new RawActorPoseSnapshot(
                    seenAtUtc,
                    packetSequence,
                    actionSequence,
                    targetIndex,
                    sampleSource,
                    battleNpc.EntityId,
                    battleNpc.Name.TextValue,
                    ReplayActorKind.Enemy,
                    2000 + battleNpc.ObjectIndex,
                    0,
                    string.Empty,
                    battleNpc.Position,
                    battleNpc.Rotation,
                    battleNpc.CurrentHp,
                    CalculateShieldHp(battleNpc, battleNpc.MaxHp),
                    battleNpc.MaxHp,
                    battleNpc.IsDead || battleNpc.CurrentHp == 0,
                    battleNpc.IsTargetable,
                    float.IsFinite(battleNpc.HitboxRadius) ? battleNpc.HitboxRadius : 0,
                    battleNpc.BaseId);
                return IsUsableReplayPosition(battleNpc.Position);
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Could not capture Better Deaths action-effect replay pose for {EntityId:X8}.", entityId);
        }

        return false;
    }

    private long GetNextRawActionEffectSequence()
    {
        lock (rawCombatQueueLock)
        {
            return nextRawActionEffectSequence++;
        }
    }

    private long GetNextRawCombatLogSequence()
    {
        lock (rawCombatQueueLock)
        {
            return nextRawCombatLogSequence++;
        }
    }

    private long GetNextRawEffectResultSequence()
    {
        lock (rawCombatQueueLock)
        {
            return nextRawEffectResultSequence++;
        }
    }

    private long GetNextRawActorControlSequence()
    {
        lock (rawCombatQueueLock)
        {
            return nextRawActorControlSequence++;
        }
    }

    private long GetNextRawMapEffectSequence()
    {
        lock (rawCombatQueueLock)
        {
            return nextRawMapEffectSequence++;
        }
    }

    private uint GetNextResolvedCombatEventOrdinal()
    {
        return nextResolvedCombatEventOrdinal > uint.MaxValue
            ? uint.MaxValue
            : (uint)nextResolvedCombatEventOrdinal++;
    }

    private void EnqueueRawActionEffectPacket(RawActionEffectPacket packet)
    {
        lock (rawCombatQueueLock)
        {
            packet = packet with { DamageCaptureOrder = nextDamageCaptureOrder++ };
            rawActionEffectPackets.Enqueue(packet);
            while (rawActionEffectPackets.Count > MaxRawActionEffectPackets)
            {
                var lost = rawActionEffectPackets.Dequeue();
                damageParsingModule.Evidence?.Record("InputLoss", DateTime.UtcNow, new { Stream = "Action", Reason = "Capacity", lost.Sequence, lost.SeenAtUtc, Count = 1, lost.DamageCaptureOrder, lost.CaptureForDamageParsing });
            }
        }
    }

    private void EnqueueRawCombatLogMessage(RawCombatLogMessage message)
    {
        lock (rawCombatQueueLock)
        {
            rawCombatLogMessages.Enqueue(message);
            while (rawCombatLogMessages.Count > MaxRawCombatLogMessages)
            {
                var lost = rawCombatLogMessages.Dequeue();
                damageParsingModule.Evidence?.Record("InputLoss", DateTime.UtcNow, new { Stream = "CombatLog", Reason = "Capacity", lost.Sequence, lost.SeenAtUtc, Count = 1 });
            }
        }
    }

    private void EnqueueRawEffectResultPacket(RawEffectResultPacket packet)
    {
        lock (rawCombatQueueLock)
        {
            packet = packet with { DamageCaptureOrder = nextDamageCaptureOrder++ };
            rawEffectResultPackets.Enqueue(packet);
            while (rawEffectResultPackets.Count > MaxRawEffectResultPackets)
            {
                var lost = rawEffectResultPackets.Dequeue();
                damageParsingModule.Evidence?.Record("InputLoss", DateTime.UtcNow, new { Stream = "EffectResult", Reason = "Capacity", lost.Sequence, lost.SeenAtUtc, Count = 1, lost.DamageCaptureOrder, lost.CaptureForDamageParsing });
            }
        }
    }

    private void EnqueueRawActorControlPacket(RawActorControlPacket packet)
    {
        lock (rawCombatQueueLock)
        {
            packet = packet with { DamageCaptureOrder = nextDamageCaptureOrder++ };
            rawActorControlPackets.Enqueue(packet);
            while (rawActorControlPackets.Count > MaxRawActorControlPackets)
            {
                var lost = rawActorControlPackets.Dequeue();
                damageParsingModule.Evidence?.Record("InputLoss", DateTime.UtcNow, new { Stream = "ActorControl", Reason = "Capacity", lost.Sequence, lost.SeenAtUtc, Count = 1, lost.DamageCaptureOrder, lost.CaptureForDamageParsing });
            }
        }
    }

    private void EnqueueRawMapEffectPacket(RawMapEffectPacket packet)
    {
        lock (rawCombatQueueLock)
        {
            rawMapEffectPackets.Enqueue(packet);
            while (rawMapEffectPackets.Count > MaxRawMapEffectPackets)
            {
                rawMapEffectPackets.Dequeue();
            }
        }
    }

    private void ResolveRawCombatQueues(DateTime now)
    {
        RecordTimingHealth(now);
        var mapEffectPackets = DrainRawMapEffectPackets(now);
        mapEffectPackets.Sort(static (left, right) => left.Sequence.CompareTo(right.Sequence));
        foreach (var packet in mapEffectPackets)
        {
            ResolveRawMapEffectPacket(packet);
        }

        List<RawActionEffectPacket> actionPackets;
        List<RawEffectResultPacket> effectResultPackets;
        List<RawActorControlPacket> actorControlPackets;
        List<RawStatusTimingUpdate> statusTimingUpdates;
        // Take one receive snapshot so no later status can overtake an undrained action.
        lock (rawCombatQueueLock)
        {
            actionPackets = DrainRawActionEffectPackets(now);
            effectResultPackets = DrainRawEffectResultPackets(now);
            actorControlPackets = DrainRawActorControlPackets(now);
            statusTimingUpdates = [.. rawStatusTimingUpdates];
            rawStatusTimingUpdates.Clear();
            if (droppedStatusTimingUpdates > 0)
            {
                Log.Warning("Better Deaths status timing capture lost {Count} updates before queue processing.", droppedStatusTimingUpdates);
                QueueDebugCaptureRecord("DamageMeterStatusTimingLoss", new { Count = droppedStatusTimingUpdates });
                damageParsingModule.Evidence?.Record("InputLoss", now, new { Stream = "StatusTiming", Reason = "QueueCapacity", Count = droppedStatusTimingUpdates });
                droppedStatusTimingUpdates = 0;
            }
        }
        // Record status evidence from this receive batch before any pass can freeze a death record.
        CaptureReviewStatusHistory(actionPackets, effectResultPackets, actorControlPackets, statusTimingUpdates);
        // Death detection keeps its existing resolution passes; damage parsing retains receive order.
        var damagePackets = new List<(long CaptureOrder, object Packet)>();
        damagePackets.AddRange(actionPackets.Where(packet => packet.CaptureForDamageParsing)
            .Select(packet => (packet.DamageCaptureOrder, (object)packet)));
        damagePackets.AddRange(effectResultPackets.Where(packet => packet.CaptureForDamageParsing)
            .Select(packet => (packet.DamageCaptureOrder, (object)packet)));
        damagePackets.AddRange(actorControlPackets.Where(packet => packet.CaptureForDamageParsing)
            .Select(packet => (packet.DamageCaptureOrder, (object)packet)));
        damagePackets.AddRange(statusTimingUpdates.Where(packet => packet.CaptureForDamageParsing)
            .Select(packet => (packet.DamageCaptureOrder, (object)packet)));
        foreach (var entry in damagePackets.OrderBy(entry => entry.CaptureOrder))
        {
            if (damageParsingModule.Evidence is { } watcher) RecordEvidenceReceipt(watcher, entry.Packet);
            switch (entry.Packet)
            {
                case RawActionEffectPacket action:
                    ParseDamageActionEffectPacket(action);
                    break;
                case RawEffectResultPacket result:
                    ObserveDamageEffectResult(result);
                    break;
                case RawActorControlPacket control:
                    ParseDamageActorControl(control);
                    break;
                case RawStatusTimingUpdate status:
                    ObserveStatusTiming(status);
                    break;
            }
        }
        actionPackets.Sort(static (left, right) => left.Sequence.CompareTo(right.Sequence));
        foreach (var packet in actionPackets)
        {
            if (packet.CaptureForReview)
            {
                AddActionEffectReplayPoseSamples(packet);
                ResolveRawActionEffectPacket(packet);
            }
        }

        var combatLogMessages = DrainRawCombatLogMessages(now);
        combatLogMessages.Sort(static (left, right) => left.Sequence.CompareTo(right.Sequence));
        foreach (var message in combatLogMessages)
        {
            ResolveRawCombatLogMessage(message);
        }

        effectResultPackets.Sort(static (left, right) => left.Sequence.CompareTo(right.Sequence));
        foreach (var packet in effectResultPackets)
        {
            if (packet.CaptureForReview)
            {
                ResolveRawEffectResultPacket(packet);
            }
        }

        actorControlPackets.Sort(static (left, right) => left.Sequence.CompareTo(right.Sequence));
        foreach (var packet in actorControlPackets)
        {
            if (packet.CaptureForReview)
            {
                ResolveRawActorControlPacket(packet);
            }
        }
        RefreshRecentPossibleMitigations();
    }

    private List<RawActionEffectPacket> DrainRawActionEffectPackets(DateTime now)
    {
        lock (rawCombatQueueLock)
        {
            var cutoff = now - TimeSpan.FromSeconds(RawActionEffectRetentionSeconds);
            while (rawActionEffectPackets.Count > 0 && rawActionEffectPackets.Peek().SeenAtUtc < cutoff)
            {
                var lost = rawActionEffectPackets.Dequeue();
                damageParsingModule.Evidence?.Record("InputLoss", DateTime.UtcNow, new { Stream = "Action", Reason = "Retention", lost.Sequence, lost.SeenAtUtc, Count = 1, lost.DamageCaptureOrder, lost.CaptureForDamageParsing });
            }

            if (rawActionEffectPackets.Count == 0)
            {
                return [];
            }

            var packets = rawActionEffectPackets.ToList();
            rawActionEffectPackets.Clear();
            return packets;
        }
    }

    private List<RawCombatLogMessage> DrainRawCombatLogMessages(DateTime now)
    {
        lock (rawCombatQueueLock)
        {
            var cutoff = now - TimeSpan.FromSeconds(RawCombatLogRetentionSeconds);
            while (rawCombatLogMessages.Count > 0 && rawCombatLogMessages.Peek().SeenAtUtc < cutoff)
            {
                var lost = rawCombatLogMessages.Dequeue();
                damageParsingModule.Evidence?.Record("InputLoss", DateTime.UtcNow, new { Stream = "CombatLog", Reason = "Retention", lost.Sequence, lost.SeenAtUtc, Count = 1 });
            }

            if (rawCombatLogMessages.Count == 0)
            {
                return [];
            }

            var messages = rawCombatLogMessages.ToList();
            rawCombatLogMessages.Clear();
            return messages;
        }
    }

    private List<RawEffectResultPacket> DrainRawEffectResultPackets(DateTime now)
    {
        lock (rawCombatQueueLock)
        {
            var cutoff = now - TimeSpan.FromSeconds(RawCombatLogRetentionSeconds);
            while (rawEffectResultPackets.Count > 0 && rawEffectResultPackets.Peek().SeenAtUtc < cutoff)
            {
                var lost = rawEffectResultPackets.Dequeue();
                damageParsingModule.Evidence?.Record("InputLoss", DateTime.UtcNow, new { Stream = "EffectResult", Reason = "Retention", lost.Sequence, lost.SeenAtUtc, Count = 1, lost.DamageCaptureOrder, lost.CaptureForDamageParsing });
            }

            if (rawEffectResultPackets.Count == 0)
            {
                return [];
            }

            var packets = rawEffectResultPackets.ToList();
            rawEffectResultPackets.Clear();
            return packets;
        }
    }

    private List<RawActorControlPacket> DrainRawActorControlPackets(DateTime now)
    {
        lock (rawCombatQueueLock)
        {
            var cutoff = now - TimeSpan.FromSeconds(RawCombatLogRetentionSeconds);
            while (rawActorControlPackets.Count > 0 && rawActorControlPackets.Peek().SeenAtUtc < cutoff)
            {
                var lost = rawActorControlPackets.Dequeue();
                damageParsingModule.Evidence?.Record("InputLoss", DateTime.UtcNow, new { Stream = "ActorControl", Reason = "Retention", lost.Sequence, lost.SeenAtUtc, Count = 1, lost.DamageCaptureOrder, lost.CaptureForDamageParsing });
            }

            if (rawActorControlPackets.Count == 0)
            {
                return [];
            }

            var packets = rawActorControlPackets.ToList();
            rawActorControlPackets.Clear();
            return packets;
        }
    }

    private List<RawMapEffectPacket> DrainRawMapEffectPackets(DateTime now)
    {
        lock (rawCombatQueueLock)
        {
            var cutoff = now - TimeSpan.FromSeconds(RawCombatLogRetentionSeconds);
            while (rawMapEffectPackets.Count > 0 && rawMapEffectPackets.Peek().SeenAtUtc < cutoff)
            {
                rawMapEffectPackets.Dequeue();
            }

            if (rawMapEffectPackets.Count == 0)
            {
                return [];
            }

            var packets = rawMapEffectPackets.ToList();
            rawMapEffectPackets.Clear();
            return packets;
        }
    }
}
