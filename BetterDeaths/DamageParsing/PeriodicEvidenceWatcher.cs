namespace BetterDeaths.DamageParsing;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

// The parser supplies immutable values at its decision points. Only the writer touches disk.
internal sealed class PeriodicEvidenceWatcher : IDisposable
{
    internal const int MaxFiles = 96;
    private const int MaxQueueRows = 8192;
    private const int MaxPreRollRows = 2048;
    private const long DefaultFileLimit = 64L << 20;
    private const long DefaultDirectoryLimit = 12 * DefaultFileLimit;
    private static readonly TimeSpan PreRoll = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan AfterEnd = TimeSpan.FromSeconds(2);
    private static readonly JsonSerializerOptions Json = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() },
    };
    private sealed record Row(string Kind, DateTime SeenAtUtc, object Data, bool PreEncounter = false);
    private sealed record CloseInfo(string Reason, int DroppedQueueRows);
    private readonly object gate = new();
    private readonly Queue<Row> preRoll = new();
    private readonly BlockingCollection<Row> queue = new();
    private readonly Task writer;
    private readonly Timer closeTimer;
    private readonly string directory;
    private readonly long fileLimit;
    private readonly long directoryLimit;
    private readonly Action<Exception>? onFailure;
    private bool active;
    private bool disposed;
    private int lost;
    private volatile string? lastError;
    private int preRollEvictions;
    private DateTime latestPreRoll;
    private DateTime closeAt;
    private long closeTimestamp;
    private string? closeReason;

    public string? LastError => lastError;

    public PeriodicEvidenceWatcher(string directory, Action<Exception>? onFailure = null, long fileLimit = DefaultFileLimit,
        long directoryLimit = DefaultDirectoryLimit)
    {
        this.directory = Path.GetFullPath(directory);
        this.fileLimit = fileLimit;
        this.directoryLimit = directoryLimit;
        this.onFailure = onFailure;
        closeTimer = new Timer(_ => SealWhenDue());
        writer = Task.Factory.StartNew(WriteLoop, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public void Record(string kind, DateTime at, object data)
    {
        lock (gate)
        {
            if (disposed) return;
            if (active)
            {
                if (queue.Count >= MaxQueueRows) { lost++; return; }
                queue.Add(new(kind, at, data));
                return;
            }
            if (closeReason is not null && at >= closeAt - AfterEnd && at <= closeAt + AfterEnd &&
                Stopwatch.GetElapsedTime(closeTimestamp) < AfterEnd)
            {
                if (queue.Count < MaxQueueRows)
                    queue.Add(new("AfterEncounter", at, new { OriginalKind = kind, Payload = data }));
                else lost++;
            }
            if (at > latestPreRoll) latestPreRoll = at;
            while (preRoll.TryPeek(out var first) && latestPreRoll - first.SeenAtUtc > PreRoll)
                preRoll.Dequeue();
            if (preRoll.Count == MaxPreRollRows) { preRoll.Dequeue(); preRollEvictions++; }
            preRoll.Enqueue(new(kind, at, data));
        }
    }

    public bool Begin(DateTime at, bool enabledMidPull = false)
    {
        lock (gate)
        {
            if (active || disposed) return false;
            Seal();
            active = true;
            queue.Add(new("EncounterStart", at, new { Version = 2, EnabledMidPull = enabledMidPull, PreRollSeconds = PreRoll.TotalSeconds, PreRollEvictions = preRollEvictions }));
            int allowance = Math.Max(0, MaxQueueRows - queue.Count);
            foreach (var row in preRoll.Where(r => at - r.SeenAtUtc <= PreRoll))
            {
                if (allowance-- > 0) queue.Add(row with { PreEncounter = true });
                else lost++;
            }
            preRoll.Clear();
            preRollEvictions = 0;
            latestPreRoll = default;
            return true;
        }
    }

    public void End(DateTime at, string reason, IReadOnlyList<ParsedDamageEvent>? raidInputs = null)
    {
        lock (gate)
        {
            if (!active) return;
            if (raidInputs is not null)
            {
                // Keep the corrected input in calculator order. Encounter history retains only totals.
                Record("RaidInputCount", at, new { Count = raidInputs.Count });
                foreach (var chunk in raidInputs.Chunk(64))
                    Record("RaidInputEvents", at, chunk);
            }
            closeReason = reason;
            closeAt = at;
            closeTimestamp = Stopwatch.GetTimestamp();
            closeTimer.Change(AfterEnd, Timeout.InfiniteTimeSpan);
            active = false;
            preRoll.Clear();
            preRollEvictions = 0;
            latestPreRoll = default;
        }
    }

    private void SealWhenDue()
    {
        lock (gate)
        {
            if (closeReason is null || disposed) return;
            var remaining = AfterEnd - Stopwatch.GetElapsedTime(closeTimestamp);
            if (remaining > TimeSpan.Zero) closeTimer.Change(remaining, Timeout.InfiniteTimeSpan);
            else Seal();
        }
    }

    private void Seal()
    {
        if (closeReason is null) return;
        queue.Add(new("EncounterEnd", closeAt, new CloseInfo(closeReason, lost)));
        closeReason = null;
        lost = 0;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            End(DateTime.UtcNow, "Watcher stopped");
            Seal();
            disposed = true;
            queue.CompleteAdding();
        }
        closeTimer.Dispose();
        writer.GetAwaiter().GetResult();
        queue.Dispose();
    }

    private void WriteLoop()
    {
        StreamWriter? output = null;
        FileStream? file = null;
        int droppedForSize = 0;
        var counts = new Dictionary<string, int>();
        try
        {
            foreach (var row in queue.GetConsumingEnumerable())
            {
                try
                {
                    if (row.Kind == "EncounterStart")
                    {
                        Directory.CreateDirectory(directory);
                        var path = Path.Combine(directory, $"pull-{row.SeenAtUtc:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.jsonl.gz");
                        file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                        output = new StreamWriter(new GZipStream(file, CompressionLevel.Fastest), new UTF8Encoding(false)) { NewLine = "\n" };
                        long retainedBytes = fileLimit;
                        int retainedFiles = 1;
                        foreach (var old in new DirectoryInfo(directory).GetFiles("pull-*")
                                     .Where(f => f.FullName != path && (f.Name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) ||
                                         f.Name.EndsWith(".jsonl.gz", StringComparison.OrdinalIgnoreCase))).OrderByDescending(f => f.LastWriteTimeUtc)
                                     .ThenByDescending(f => f.Name, StringComparer.Ordinal))
                        {
                            try
                            {
                                retainedBytes += old.Length;
                                if (++retainedFiles > MaxFiles || retainedBytes > directoryLimit)
                                    old.Delete();
                            }
                            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ReportFailure(e); }
                        }
                        droppedForSize = 0;
                        counts.Clear();
                    }
                    if (output is null) continue;
                    if (row.Data is CloseInfo close)
                    {
                        var footer = new Row(row.Kind, row.SeenAtUtc, new { close.Reason, close.DroppedQueueRows, DroppedForSize = droppedForSize, RowsWritten = counts });
                        output.WriteLine(JsonSerializer.Serialize(footer, Json));
                        output.Dispose();
                        output = null;
                        continue;
                    }
                    if (row.Kind != "EncounterStart" && file!.Position >= fileLimit) { droppedForSize++; continue; }
                    var line = JsonSerializer.Serialize(row, Json);
                    output.WriteLine(line);
                    counts[row.Kind] = counts.GetValueOrDefault(row.Kind) + 1;
                    if (row.Kind is "TickResult" or "EncounterStart" or "TimingHealth") output.Flush();
                }
                catch (Exception e)
                {
                    // A file without its footer is incomplete. Resume on the next encounter.
                    try { output?.Dispose(); } catch (IOException) { }
                    try { file?.Dispose(); } catch (IOException) { }
                    output = null;
                    ReportFailure(e);
                }
            }
        }
        finally { output?.Dispose(); }
    }

    private void ReportFailure(Exception error)
    {
        lastError = error.Message;
        onFailure?.Invoke(error);
    }

    // Snapshots are immutable. Project their audit fields on the writer thread.
    internal static IEnumerable<object> Buffs(IReadOnlyList<DamageStatusSnapshot> items) =>
        items.Select(s => new { s.StatusId, SourceId = s.Source.EntityId, s.Parameter, s.HasParameter, s.AppliedParameter, s.RemainingTime, s.StatusSlot, s.ApplicationSequence });

    public void Status(DamageStatusApplication s) => Record("Status", s.SeenAtUtc, new
    {
        TargetId = s.Target.EntityId,
        SourceId = s.Source.EntityId,
        s.StatusId,
        s.ActionId,
        s.IsRemoval,
        s.IsPeriodicDamage,
        s.ObservationKind,
        s.ApplicationSequence,
        s.StatusSlot,
        s.Parameter,
        s.HasParameter,
        s.AppliedParameter,
        s.DurationSeconds,
        s.CapturedAtUtc,
        s.PeriodicPotency,
        s.BaseDamageLowByte,
        s.CriticalRateLowByte,
        s.EffectParameterByte,
        s.SourceBaseRates,
        s.SourceStatusActorId,
        s.HasSourceStatusSnapshot,
        s.HasTargetStatusSnapshot,
        s.IsReactiveDamage,
        s.SnapshotKey,
        s.ActionCategoryId,
        s.DamageType,
        s.ElementType,
        SourceBuffs = s.IsPeriodicDamage || s.HasSourceStatusSnapshot || s.SourceStatuses.Count > 0 ? Buffs(s.SourceStatuses) : null,
        TargetBuffs = s.IsPeriodicDamage || s.HasTargetStatusSnapshot || s.TargetStatuses.Count > 0 ? Buffs(s.TargetStatuses) : null,
    });

    public void Tick(PeriodicDamageTick t) => Record("TickInput", t.SeenAtUtc, new
    {
        t.PacketSequence,
        TargetId = t.Target.EntityId,
        SourceId = t.Source?.EntityId ?? 0,
        t.StatusId,
        t.StatusName,
        t.Amount,
        t.CapturedAtUtc,
        t.TargetHp,
        t.TargetStatusesClearedOnDeath,
        t.TargetEffects,
        ObservedTargetStatuses = t.ObservedTargetStatuses is null ? null : Buffs(t.ObservedTargetStatuses),
    });

    public void Result(PeriodicDamageTick t, IReadOnlyList<ParsedDamageEvent> hits) => Record("TickResult", t.SeenAtUtc, new
    {
        t.PacketSequence,
        TargetId = t.Target.EntityId,
        t.StatusId,
        t.Amount,
        t.TargetStatusesClearedOnDeath,
        Hits = hits.Select(h => new
        {
            h.EventId,
            SourceId = h.Source.EntityId,
            AttributedSourceId = (h.AttributedSource ?? h.Source).EntityId,
            TargetId = h.Target.EntityId,
            h.StatusId,
            h.ActionId,
            h.ActionName,
            h.Amount,
            h.RawMeterAmount,
            h.EffectiveMeterAmount,
            h.RawRaidAmount,
            h.MeterEligibility,
            h.ResolutionQuality,
            h.ExcludedFromPersonalMeter,
            ClassJobId = (h.AttributedSource ?? h.Source).ClassJobId,
            h.MeterAggregateAmount,
            h.TargetHpBefore,
            h.TargetHpAfter,
            h.OverkillDamage,
            h.AbsorbedDamage,
            h.PeriodicAllocationBasis,
            h.AttributionQuality,
            h.PeriodicCandidateCount,
            h.PeriodicAllocationWeight,
            h.PeriodicMeterUsesEstimate,
            h.PeriodicEstimateUnavailableReason,
            h.PeriodicCompatibilityEstimate,
            h.PeriodicEstimateInputs,
            h.PeriodicRollKnown,
            h.Critical,
            h.DirectHit,
            h.RecoveredFromTargetStatus,
            SourceBuffs = Buffs(h.SourceStatuses),
            TargetBuffs = Buffs(h.TargetStatuses),
        }).ToArray(),
    });
}
