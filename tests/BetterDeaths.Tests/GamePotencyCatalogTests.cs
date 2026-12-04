using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BetterDeaths.DamageParsing;

namespace BetterDeaths.Tests;

public sealed class GamePotencyCatalogTests
{
    [Fact]
    public void GameAndCalibrationKeepDistinctUnitsForTheSameHit()
    {
        using var game = Resource("GamePotencies.json");
        var rows = game.RootElement.GetProperty("Actions").EnumerateArray().ToDictionary(r => r.GetProperty("Id").GetUInt32());
        Assert.Equal(660, rows[16498].GetProperty("Primary").GetDecimal()); // Drill, including the level 94 trait.
        Assert.Equal(650, PeriodicCalibrationCatalog.GetPotency(16498, false, false));
        Assert.Equal(495, rows[25788].GetProperty("Secondary").GetDecimal()); // Chain Saw, 25% falloff.
        Assert.Equal(465, PeriodicCalibrationCatalog.GetPotency(25788, false, true));
        Assert.Equal(600, rows[25849].GetProperty("Primary").GetDecimal()); // Ifrit-Egi's Inferno.
        Assert.Equal(800, rows[25852].GetProperty("Primary").GetDecimal()); // Ruby Ifrit's Inferno.
        Assert.True(PeriodicCalibrationCatalog.Contains(16496)); // Variable gauge, excluded from fixed-hit sampling.
        Assert.Equal(0, PeriodicCalibrationCatalog.GetPotency(16496, false, false));
        Assert.False(PeriodicCalibrationCatalog.Contains(50000));
    }

    [Fact]
    public void AllPreviousActionSlotsAndVariableStatusesRetainTheirEffectiveValues()
    {
        using var game = Resource("GamePotencies.json");
        using var model = Resource("PeriodicCalibrationCatalog.json");
        var ids = game.RootElement.GetProperty("Actions").EnumerateArray().Select(r => r.GetProperty("Id").GetUInt32())
            .Concat(game.RootElement.GetProperty("Unrated").EnumerateArray().Select(v => v.GetUInt32())).Order().ToArray();
        Assert.Equal(672, ids.Length);
        var lines = new List<string>();
        foreach (var id in ids)
        {
            Assert.True(PeriodicCalibrationCatalog.Contains(id));
            var values = new List<double> { id };
            foreach (var secondary in new[] { false, true })
                foreach (var combo in new[] { false, true })
                    values.Add(PeriodicCalibrationCatalog.GetPotency(id, combo, secondary));
            lines.Add(string.Join(",", values.Select(v => v.ToString("R", CultureInfo.InvariantCulture))));
        }
        var statuses = model.RootElement.GetProperty("VariableDamageStatuses").EnumerateArray().Select(v => v.GetUInt32()).Order().ToArray();
        Assert.All(statuses, id => Assert.True(PeriodicCalibrationCatalog.SupportsVariableDamageStatus(id)));
        lines.Add(string.Join(",", statuses));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines)));
        // Fingerprint taken from the effective v2 profile before the resource migration.
        Assert.Equal("58C4137416740BEDD55FACBA4B6957C73E3AE738C162A7B3E47DA0E9BCADF512", Convert.ToHexString(hash));
    }

    private static JsonDocument Resource(string file)
    {
        using var stream = typeof(PeriodicCalibrationCatalog).Assembly.GetManifestResourceStream("BetterDeaths.DamageParsing." + file)!;
        return JsonDocument.Parse(stream);
    }
}
