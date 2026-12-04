namespace BetterDeaths;

using BetterDeaths.DamageParsing;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Network;
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

public sealed partial class Plugin
{
    private const string ZoneReceiveSignature = "E8 ?? ?? ?? ?? 4C 8B 47 10 44 8B 4F 1C";
    private const string LegacyZoneDownSignature = "E8 ?? ?? ?? ?? 4C 8B 4F 10 8B 47 1C 45";
    private const int ZoneDownMatchIndex = 2;

    [ThreadStatic]
    private static ServerFrameTimestampCapture? currentServerFrameTiming;
    private static ServerFrameTimestampCapture? CurrentServerFrameTiming => currentServerFrameTiming;
    private sealed record ServerFrameTimestampCapture(DateTime SeenAtUtc);

    private Hook<ExtractZonePacketDelegate>? serverFrameHook;
    private Hook<ReadZonePacketDelegate>? zoneReadHook;
    private bool ServerTimingReceiveEnabled => zoneReadHook?.IsEnabled == true || serverFrameHook?.IsEnabled == true;
    private Hook<PacketDispatcher.Delegates.OnReceivePacket>? packetTimingDispatchHook;
    private readonly DamagePacketTimingHandoff packetTimingHandoff = new();
    private readonly DamagePacketTimingDiagnostics packetTimingDiagnostics = new();
    private long timingExtractionCalls, timingInvalidPackets, timingDispatchCalls, timingCaptureErrors;
    private long timingActionCallbacks, timingActionsWithoutTimestamp, timingStatusCallbacks, timingStatusesWithoutTimestamp;
    private DateTime nextTimingHealthAtUtc;

    private unsafe delegate nint ExtractZonePacketDelegate(byte* state, nint allocator, byte* packetInfo,
        nint decompressionBuffer, nuint decompressionSize, nint context, nint callback, nint codec);

    private unsafe delegate byte ReadZonePacketDelegate(nint receiver, ZoneReceiveResult* output, uint connectionId, nint connection);

    [StructLayout(LayoutKind.Explicit)]
    private unsafe struct ZoneReceiveResult
    {
        [FieldOffset(0x10)] public ZoneIpcMessage* Message;
        [FieldOffset(0x18)] public ulong FrameUnixMilliseconds;
    }

    [StructLayout(LayoutKind.Explicit)]
    private unsafe struct ZoneIpcMessage
    {
        [FieldOffset(0x30)] public ulong Length;
        [FieldOffset(0x38)] public byte* Buffer;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint RtlLookupFunctionEntry(ulong controlPc, out ulong imageBase, nint historyTable);

    private unsafe void TryInitializeServerFrameTiming()
    {
        try
        {
            // The client builds one receiver each for chat, lobby and zone, in that order.
            // The two implementations have different calling conventions and result layouts.
            var matches = SigScanner.ScanAllText(ZoneReceiveSignature, CancellationToken.None).Take(4).ToArray();
            var usesReceiveResult = matches.Length != 0;
            if (!usesReceiveResult)
                matches = SigScanner.ScanAllText(LegacyZoneDownSignature, CancellationToken.None).Take(4).ToArray();
            if (matches.Length != ZoneDownMatchIndex + 1)
                throw new InvalidOperationException($"Expected three packet receiver call sites, found {matches.Length}.");

            // The call target only decompresses. Its containing function extracts one IPC
            // into the game's owned buffer; callbacks run later, after that function returns.
            var callSite = matches[ZoneDownMatchIndex];
            var function = RtlLookupFunctionEntry((ulong)callSite, out var imageBase, 0);
            if (function == 0)
                throw new InvalidOperationException("Zone packet extraction unwind metadata is unavailable.");
            var address = (nint)(imageBase + (uint)Marshal.ReadInt32(function));
            var end = (nint)(imageBase + (uint)Marshal.ReadInt32(function, 4));
            var textStart = SigScanner.Module.BaseAddress + (int)SigScanner.TextSectionOffset;
            var textEnd = textStart + SigScanner.TextSectionSize;
            if (address < textStart || end > textEnd || callSite < address || callSite >= end)
                throw new InvalidOperationException("Invalid zone packet extraction function bounds.");
            var dispatch = PacketDispatcher.StaticVirtualTablePointer;
            if (dispatch == null || dispatch->OnReceivePacket == null)
                throw new InvalidOperationException("The zone packet dispatcher is unavailable.");

            if (usesReceiveResult)
            {
                // Verify the success path actually writes the message and frame time to the
                // two output fields before treating this function as the four-argument reader.
                ReadOnlySpan<byte> outputStores = [0x4C, 0x89, 0x68, 0x10, 0x48, 0x89, 0x48, 0x18, 0xB0, 0x01];
                if (new ReadOnlySpan<byte>((void*)address, checked((int)(end - address))).IndexOf(outputStores) < 0)
                    throw new InvalidOperationException("The zone receiver's timestamp output layout is unavailable.");
                zoneReadHook = GameInteropProvider.HookFromAddress<ReadZonePacketDelegate>(address, OnReadZonePacket);
            }
            else
                serverFrameHook = GameInteropProvider.HookFromAddress<ExtractZonePacketDelegate>(address, OnExtractZonePacket);
            packetTimingDispatchHook = GameInteropProvider.HookFromAddress<PacketDispatcher.Delegates.OnReceivePacket>(
                (nint)dispatch->OnReceivePacket, OnDispatchTimedPacket);
            packetTimingDispatchHook.Enable();
            if (usesReceiveResult) zoneReadHook!.Enable();
            else serverFrameHook!.Enable();
            Log.Information("Better Deaths packet timing handoff enabled.");
        }
        catch (Exception ex)
        {
            zoneReadHook?.Dispose();
            zoneReadHook = null;
            serverFrameHook?.Dispose();
            packetTimingDispatchHook?.Dispose();
            serverFrameHook = null;
            packetTimingDispatchHook = null;
            Log.Warning(ex, "Better Deaths packet timing handoff is unavailable; the damage meter will use local receipt time.");
        }
    }

    private unsafe byte OnReadZonePacket(nint receiver, ZoneReceiveResult* output, uint connectionId, nint connection)
    {
        // A successful control message may leave the output slot untouched.
        var previous = output == null ? null : output->Message;
        var result = zoneReadHook!.Original(receiver, output, connectionId, connection);
        Interlocked.Increment(ref timingExtractionCalls);
        if (result == 0 || output == null || output->Message == null || output->Message == previous)
            return result;
        try
        {
            var message = output->Message;
            var buffer = message->Buffer;
            var received = DateTime.UtcNow;
            var reason = DamagePacketTimingRejection.MissingIpcBuffer;
            DateTime time = default;
            var valid = buffer != null && DamagePacketTimingReader.TryReadDelivery(message->Length,
                output->FrameUnixMilliseconds, received, out time, out reason);
            if (!valid)
                Interlocked.Increment(ref timingInvalidPackets);
            packetTimingHandoff.Publish((nint)buffer, valid ? *(ulong*)buffer : 0,
                valid ? *(ulong*)(buffer + 8) : 0, valid ? time : null);
            packetTimingDiagnostics.Record(reason, false, [], [], message->Length, 0, 0, received, true, buffer != null);
        }
        catch (Exception)
        {
            Interlocked.Increment(ref timingCaptureErrors);
        }
        return result;
    }

    private unsafe nint OnExtractZonePacket(byte* state, nint allocator, byte* packetInfo,
        nint decompressionBuffer, nuint decompressionSize, nint context, nint callback, nint codec)
    {
        var result = serverFrameHook!.Original(state, allocator, packetInfo, decompressionBuffer,
            decompressionSize, context, callback, codec);
        Interlocked.Increment(ref timingExtractionCalls);
        if (result == 0)
            return result;
        try
        {
            // Native extraction copies the IPC into message+0x38 and publishes its length
            // at +0x30. packetInfo+8 is the accompanying 16-byte element header.
            var buffer = *(byte**)(result + 0x38);
            var length = *(ulong*)(result + 0x30);
            var frame = state != null ? *(byte**)(state + 16) : null;
            var source = *(uint*)(result + 0x20);
            var destination = *(uint*)(result + 0x24);
            var receivedAtUtc = DateTime.UtcNow;
            ReadOnlySpan<byte> frameHeader = frame != null ? new(frame, 40) : [];
            ReadOnlySpan<byte> elementHeader = packetInfo != null ? new(packetInfo + 8, 16) : [];
            DateTime? timestamp = null;
            DamagePacketTimingRejection rejection;
            if (state == null)
                rejection = DamagePacketTimingRejection.MissingState;
            else if (frame == null)
                rejection = DamagePacketTimingRejection.MissingFrame;
            else if (packetInfo == null)
                rejection = DamagePacketTimingRejection.MissingElementHeader;
            else if (buffer == null)
                rejection = DamagePacketTimingRejection.MissingIpcBuffer;
            else if (DamagePacketTimingReader.TryRead(frameHeader, elementHeader, length,
                source, destination, receivedAtUtc, out var time, out rejection))
                timestamp = time;
            if (!timestamp.HasValue)
                Interlocked.Increment(ref timingInvalidPackets);
            packetTimingHandoff.Publish((nint)buffer, timestamp.HasValue ? *(ulong*)buffer : 0,
                timestamp.HasValue ? *(ulong*)(buffer + 8) : 0, timestamp);
            packetTimingDiagnostics.Record(rejection,
                ShouldSaveDamageMeterDebug(DamageMeterDebugTraceCategory.StatusChanges) &&
                    Volatile.Read(ref contentCaptureState) is not null,
                frameHeader, elementHeader, length, source, destination, receivedAtUtc, state != null, buffer != null);
        }
        catch (Exception)
        {
            Interlocked.Increment(ref timingCaptureErrors);
            packetTimingDiagnostics.Record(DamagePacketTimingRejection.CaptureException, false,
                [], [], 0, 0, 0, DateTime.UtcNow, false, false);
        }
        return result;
    }

    private unsafe void OnDispatchTimedPacket(PacketDispatcher* dispatcher, uint targetId, nint packet)
    {
        Interlocked.Increment(ref timingDispatchCalls);
        var previous = currentServerFrameTiming;
        currentServerFrameTiming = null;
        try
        {
            if (packet != 0)
            {
                var timestamp = packetTimingHandoff.Take(packet, *(ulong*)packet, *(ulong*)(packet + 8));
                if (timestamp is { } time)
                    currentServerFrameTiming = new(time);
            }
        }
        catch (Exception)
        {
            Interlocked.Increment(ref timingCaptureErrors);
        }
        try
        {
            // Keep one packet's nested status/action callbacks in a single queue snapshot.
            lock (rawCombatQueueLock)
            {
                packetTimingDispatchHook!.Original(dispatcher, targetId, packet);
                if (pendingTerminalTicks.Count > 0)
                {
                    try { CheckTerminalTicks(currentServerFrameTiming?.SeenAtUtc, targetId); }
                    catch (Exception)
                    {
                        pendingTerminalTicks.Clear();
                        Interlocked.Increment(ref timingCaptureErrors);
                    }
                }
            }
        }
        finally
        {
            currentServerFrameTiming = previous;
        }
    }

    private void CheckTerminalTicks(DateTime? frame, uint recipient)
    {
        // A dying enemy can still have its old statuses during the tick callback.
        // Accept its subsequent clear only from the original server frame.
        for (var i = pendingTerminalTicks.Count - 1; i >= 0; i--)
        {
            var pending = pendingTerminalTicks[i];
            if (frame != pending.ServerTime)
            {
                pendingTerminalTicks.RemoveAt(i);
                RecordTerminalTickCheck(pending);
                continue;
            }
            if (recipient != pending.TargetId) continue;
            var target = CaptureRawCombatSnapshot(recipient);
            pending.Samples++;
            pending.LastStatusCount = target is { StatusSlotCount: > 0 } ? target.Statuses.Count : null;
            if (target is not { CurrentHp: 0, StatusSlotCount: > 0, Statuses.Count: 0 } || target.MaxHp != pending.MaxHp)
                continue;
            pending.ConfirmCleared();
            pendingTerminalTicks.RemoveAt(i);
            RecordTerminalTickCheck(pending);
        }
    }

    private void RecordTerminalTickCheck(PeriodicTargetDeathCheck check) =>
        damageParsingModule.Evidence?.Record("TerminalTarget", check.ServerTime, new
        {
            check.TargetId,
            check.MaxHp,
            check.Samples,
            check.LastStatusCount,
            check.Cleared,
        });

    private void RecordTimingHealth(DateTime now, bool finalSample = false)
    {
        if (!finalSample && now < nextTimingHealthAtUtc) return;
        var debug = ShouldSaveDamageMeterDebug(DamageMeterDebugTraceCategory.StatusChanges);
        var watcher = damageParsingModule.Evidence;
        if (!debug && watcher is null) return;
        nextTimingHealthAtUtc = now.AddSeconds(10);
        var health = new
        {
            FinalSample = finalSample,
            ActionHookEnabled = actionEffectHook?.IsEnabled == true,
            EffectResultHookEnabled = effectResultHook?.IsEnabled == true,
            BasicEffectResultHookEnabled = basicEffectResultHook?.IsEnabled == true,
            ActorControlHookEnabled = actorControlHook?.IsEnabled == true,
            ExtractionHookEnabled = ServerTimingReceiveEnabled,
            DispatchHookEnabled = packetTimingDispatchHook?.IsEnabled == true,
            StatusHookEnabled = statusTimingSetHook?.IsEnabled == true && statusTimingRemoveHook?.IsEnabled == true,
            ExtractionCalls = Interlocked.Read(ref timingExtractionCalls),
            InvalidPackets = Interlocked.Read(ref timingInvalidPackets),
            DispatchCalls = Interlocked.Read(ref timingDispatchCalls),
            CaptureErrors = Interlocked.Read(ref timingCaptureErrors),
            ActionCallbacks = Interlocked.Read(ref timingActionCallbacks),
            ActionsWithoutTimestamp = Interlocked.Read(ref timingActionsWithoutTimestamp),
            StatusCallbacks = Interlocked.Read(ref timingStatusCallbacks),
            StatusCallbacksWithoutTimestamp = Interlocked.Read(ref timingStatusesWithoutTimestamp),
            Handoff = packetTimingHandoff.Snapshot(),
            Validation = packetTimingDiagnostics.Snapshot(),
        };
        watcher?.Record("TimingHealth", now, health);
        if (debug) QueueDebugCaptureRecord("DamageMeterTimingHealth", health);
    }
}
