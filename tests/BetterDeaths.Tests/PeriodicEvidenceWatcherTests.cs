namespace BetterDeaths.Tests;

using System.IO.Compression;
using System.Text.Json;
using BetterDeaths.DamageParsing;

public sealed class PeriodicEvidenceWatcherTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"bd-periodic-evidence-{Guid.NewGuid():N}");
    private static readonly DateTime Start = new(2026, 12, 3, 1, 0, 0, DateTimeKind.Utc);
    private static readonly DamageActorIdentity Enemy = new(0x40001001, "Enemy", 0, "", false, 0);
    private static readonly DamageActorIdentity Player = new(0x10001001, "Player", 0, "", true, 24);

    [Fact]
    public void CaptureIncludesHistoryFromBeforeTheWatcherWasAttached()
    {
        var module = new DamageParsingModule();
        module.SetCombatActive(true, Start.AddMinutes(-2));
        module.Process(new DamageActionPacket(1, Start.AddMinutes(-2), 1, Player, 25859, "Glare III",
            [new(0, Enemy, [new DamageActionEffect(0, 3, 0, 0, 0, 0, 16000)])])
        {
            DirectPotency = 320,
            ActionCategoryId = 2,
            CanCalibratePotency = true,
        });
        module.EndEncounter(Start.AddMinutes(-1), "Prior pull");
        using (var watcher = new PeriodicEvidenceWatcher(directory))
        {
            module.AttachEvidence(watcher);
            module.SetCombatActive(true, Start);
            module.SetCombatActive(true, Start.AddMilliseconds(1));
            module.EndEncounter(Start.AddSeconds(1), "Test");
        }
        var rows = ReadFile();
        var dh = Assert.Single(rows, row => Kind(row) == "DirectHitHistoryAtStart").GetProperty("Data");
        Assert.Equal(Player.EntityId, dh.GetProperty("SourceId").GetUInt32());
        Assert.Equal(1, dh.GetProperty("Count").GetInt32());
        var calibration = Assert.Single(rows, row => Kind(row) == "CalibrationHistoryAtStart").GetProperty("Data");
        Assert.Contains(calibration.GetProperty("DamageSamples").EnumerateArray(), item => item.GetDouble() > 0);
    }

    [Fact]
    public void EncounterDrainsPendingTicksAndReportsBothMissingAndCreditedApplications()
    {
        var problems = new List<Exception>();
        using (var watcher = new PeriodicEvidenceWatcher(directory, problems.Add))
        {
            var module = new DamageParsingModule();
            module.AttachEvidence(watcher);
            module.ObserveBattleLogDot(Enemy.EntityId, 1871, Start.AddSeconds(-1));
            var first = new PeriodicDamageTick(451, Start, Enemy, 0, "", 0, 600, null)
            {
                TargetEffects = [new(1871, Player.EntityId, 3, 27)],
            };
            module.SetCombatActive(true, Start);
            module.ProcessPeriodicTick(first);
            module.ObserveStatus(new(Enemy, Player, 1871, "Dia", 0, 0, "", Start.AddSeconds(1), 30, true, false, false));
            module.ProcessPeriodicTick(first with { PacketSequence = 452, SeenAtUtc = Start.AddSeconds(3) });
            Assert.NotNull(module.DetachEncounter(Start.AddSeconds(3), "test"));
            module.ObserveBattleLogDot(Enemy.EntityId, 1871, Start.AddSeconds(3.05));
        }
        Assert.Empty(problems);
        var rows = ReadFile();
        Assert.Equal("EncounterStart", Kind(rows[0]));
        Assert.Contains(rows, r => Kind(r) == "BattleLog");
        Assert.Contains(rows, r => Kind(r) == "Candidate" && r.GetProperty("Data").GetProperty("Reason").GetString() == "NoTrackedApplication");
        var hits = rows.Where(r => Kind(r) == "TickResult").Select(r => r.GetProperty("Data").GetProperty("Hits")[0]).ToArray();
        Assert.Equal(2, hits.Length);
        Assert.Equal("Unattributed", hits[0].GetProperty("AttributionQuality").GetString());
        Assert.Equal(Player.EntityId, hits[1].GetProperty("SourceId").GetUInt32());
        Assert.Equal(600u, hits[1].GetProperty("Amount").GetUInt32());
        var options = new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
        var raidInput = rows.Where(r => Kind(r) == "RaidInputEvents")
            .SelectMany(r => r.GetProperty("Data").Deserialize<ParsedDamageEvent[]>(options)!).ToArray();
        Assert.Equal(2, Assert.Single(rows, r => Kind(r) == "RaidInputCount").GetProperty("Data").GetProperty("Count").GetInt32());
        Assert.Equal(2, raidInput.Length);
        Assert.Equal(hits[1].GetProperty("EventId").GetString(), raidInput[1].EventId);
        Assert.Equal(Player.EntityId, raidInput[1].Source.EntityId);
        Assert.Equal("BattleLog", Assert.Single(rows, r => Kind(r) == "AfterEncounter").GetProperty("Data").GetProperty("OriginalKind").GetString());
        Assert.Equal("EncounterEnd", Kind(rows[^1]));
        Assert.Equal(2, rows[^1].GetProperty("Data").GetProperty("RowsWritten").GetProperty("TickInput").GetInt32());
        Assert.Equal(0, rows[^1].GetProperty("Data").GetProperty("DroppedQueueRows").GetInt32());
    }

    [Fact]
    public void NonPeriodicStatusKeepsTheBuffsAndDirectActionMetadataNeededForReplay()
    {
        using (var watcher = new PeriodicEvidenceWatcher(directory))
        {
            var module = new DamageParsingModule();
            module.AttachEvidence(watcher);
            module.SetCombatActive(true, Start);
            module.Process(new DamageActionPacket(1, Start, 20, Player, 7, "Test", [
                new(0, Enemy with { BaseId = 17828 }, [new(0, 3, 0, 0, 0, 0, 1200)])])
            {
                ActionCategoryId = 2,
                SecondaryTargetPotencyMultiplier = 0.4,
                HasDamageConfirmations = true,
            });
            module.ObserveStatus(new(Enemy, Player, 2964, "Radiant Finale", 0, 0, "", Start, 20, false, false, false)
            {
                HasSourceStatusSnapshot = true,
                SourceStatuses = [new(2964, Player, 0, 20) { AppliedParameter = 6, ApplicationSequence = 20 }],
                HasTargetStatusSnapshot = true,
            });
        }
        var rows = ReadFile();
        var action = Assert.Single(rows, r => Kind(r) == "Action").GetProperty("Data");
        Assert.Equal(2, action.GetProperty("ActionCategoryId").GetInt32());
        Assert.Equal(0.4, action.GetProperty("SecondaryTargetPotencyMultiplier").GetDouble());
        Assert.True(action.GetProperty("HasDamageConfirmations").GetBoolean());
        Assert.Equal(17828, action.GetProperty("Targets")[0].GetProperty("TargetBaseId").GetInt32());
        var status = Assert.Single(rows, r => Kind(r) == "Status").GetProperty("Data");
        Assert.Equal(6, status.GetProperty("SourceBuffs")[0].GetProperty("AppliedParameter").GetInt32());
        Assert.Equal(20, status.GetProperty("SourceBuffs")[0].GetProperty("ApplicationSequence").GetInt32());
        Assert.Equal(0, status.GetProperty("TargetBuffs").GetArrayLength());
    }

    [Fact]
    public void SizeLimitAndStoppingMidEncounterAreExplicit()
    {
        using (var watcher = new PeriodicEvidenceWatcher(directory, fileLimit: 1))
        {
            watcher.Begin(Start, true);
            watcher.Record("TickInput", Start, new { Amount = 123 });
        }
        var rows = ReadFile();
        Assert.True(rows[0].GetProperty("Data").GetProperty("EnabledMidPull").GetBoolean());
        Assert.Equal(1, rows[^1].GetProperty("Data").GetProperty("DroppedForSize").GetInt32());
        Assert.Equal("Watcher stopped", rows[^1].GetProperty("Data").GetProperty("Reason").GetString());
    }

    private JsonElement[] ReadFile() => ReadRows(Assert.Single(Directory.GetFiles(directory)));

    private static JsonElement[] ReadRows(string path)
    {
        using var file = File.OpenRead(path);
        using var compressed = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(compressed);
        var rows = new List<JsonElement>();
        while (reader.ReadLine() is { } line) rows.Add(JsonSerializer.Deserialize<JsonElement>(line));
        return rows.ToArray();
    }

    [Fact]
    public void RepeatedEvidenceConsumesOnlyItsCompressedSize()
    {
        const int limit = 8192;
        using (var watcher = new PeriodicEvidenceWatcher(directory, fileLimit: limit))
        {
            watcher.Begin(Start);
            for (int i = 0; i < 100; i++) watcher.Record("Status", Start, new { Index = i, Detail = new string('x', 2048) });
            watcher.End(Start.AddSeconds(1), "complete");
        }
        var path = Assert.Single(Directory.GetFiles(directory));
        Assert.EndsWith(".jsonl.gz", path);
        Assert.True(new FileInfo(path).Length < limit);
        var rows = ReadRows(path);
        Assert.Equal(Enumerable.Range(0, 100), rows.Where(r => Kind(r) == "Status").Select(r => r.GetProperty("Data").GetProperty("Index").GetInt32()));
        Assert.Equal(0, rows[^1].GetProperty("Data").GetProperty("DroppedForSize").GetInt32());
    }

    private static string? Kind(JsonElement row) => row.GetProperty("Kind").GetString();

    [Fact]
    public void NewEncounterSealsPriorFileAndRetentionKeepsNewestCompletedPulls()
    {
        var errors = new List<Exception>();
        Directory.CreateDirectory(directory);
        var legacy = Path.Combine(directory, "pull-legacy.jsonl");
        File.WriteAllText(legacy, "{}\n");
        File.SetLastWriteTimeUtc(legacy, Start.AddDays(-1));
        using (var watcher = new PeriodicEvidenceWatcher(directory, errors.Add))
        {
            for (int i = 0; i < PeriodicEvidenceWatcher.MaxFiles + 2; i++)
            {
                var start = Start.AddSeconds(i * 30);
                watcher.Record("Status", start.AddSeconds(-1), new { Sequence = i });
                watcher.Begin(start);
                watcher.End(start.AddSeconds(5), "test");
            }
        }
        Assert.Empty(errors);
        var files = Directory.GetFiles(directory);
        Assert.False(File.Exists(legacy));
        Assert.Equal(PeriodicEvidenceWatcher.MaxFiles, files.Length);
        foreach (var file in files)
        {
            var rows = ReadRows(file);
            Assert.Equal("EncounterStart", Kind(rows[0]));
            Assert.True(Assert.Single(rows, r => Kind(r) == "Status").GetProperty("PreEncounter").GetBoolean());
            Assert.Equal("EncounterEnd", Kind(rows[^1]));
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }

    [Fact]
    public void RotationReservesSpaceForTheOpenCaptureWithinTheDirectoryBudget()
    {
        Directory.CreateDirectory(directory);
        var older = Path.Combine(directory, "pull-older.jsonl");
        var newer = Path.Combine(directory, "pull-newer.jsonl");
        File.WriteAllBytes(older, new byte[2000]);
        File.WriteAllBytes(newer, new byte[2000]);
        File.SetLastWriteTimeUtc(older, Start.AddHours(-2));
        File.SetLastWriteTimeUtc(newer, Start.AddHours(-1));
        using (var watcher = new PeriodicEvidenceWatcher(directory, fileLimit: 4096, directoryLimit: 7000))
            watcher.Begin(Start);
        Assert.False(File.Exists(older));
        Assert.True(File.Exists(newer));
        Assert.Single(Directory.GetFiles(directory, "*.gz"));
    }
}
