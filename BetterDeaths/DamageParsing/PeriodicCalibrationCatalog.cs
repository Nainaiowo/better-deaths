namespace BetterDeaths.DamageParsing;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

internal static class PeriodicCalibrationCatalog
{
    private sealed record Profile(uint Id, double Primary, double Combo, double Secondary, double SecondaryCombo);
    private sealed record GameCatalog(int Schema, string GameBuild, byte ReferenceLevel, Profile[] Actions, uint[] Unrated);
    private sealed record Adjustment(uint Id, double? Primary = null, double? Combo = null,
        double? Secondary = null, double? SecondaryCombo = null);
    private sealed record Calibration(int Schema, int Version, string GameBuild, Adjustment[] Overrides, uint[] Excluded,
        uint[] VariableDamageStatuses);
    private sealed record Catalog(Dictionary<uint, Profile?> Profiles, HashSet<uint> VariableStatuses);

    private static readonly JsonSerializerOptions Options = new()
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };
    private static readonly Catalog Data = Load();

    public static bool Contains(uint actionId) => Data.Profiles.ContainsKey(actionId);

    public static bool SupportsVariableDamageStatus(uint statusId) => Data.VariableStatuses.Contains(statusId);

    public static double GetPotency(uint actionId, bool combo, bool secondary)
    {
        var profile = Data.Profiles[actionId];
        if (profile is null) return 0;
        return secondary ? combo ? profile.SecondaryCombo : profile.Secondary : combo ? profile.Combo : profile.Primary;
    }

    private static Catalog Load()
    {
        using var game = OpenResource("GamePotencies.json");
        using var calibration = OpenResource("PeriodicCalibrationCatalog.json");
        return Read(game, calibration);
    }

    private static Stream OpenResource(string name) => typeof(PeriodicCalibrationCatalog).Assembly
        .GetManifestResourceStream("BetterDeaths.DamageParsing." + name)
        ?? throw new InvalidDataException($"Missing meter resource {name}.");

    // Build the lookup once. A known unrated action suppresses a sample. An absent ID
    // takes the existing captured-potency path in JobDamageCalibrationPolicy.
    private static Catalog Read(Stream gameStream, Stream calibrationStream)
    {
        var game = JsonSerializer.Deserialize<GameCatalog>(gameStream, Options);
        var calibration = JsonSerializer.Deserialize<Calibration>(calibrationStream, Options);
        if (game is not { Schema: 1, ReferenceLevel: 100, Actions.Length: > 0, Unrated: not null } ||
            string.IsNullOrWhiteSpace(game.GameBuild) ||
            calibration is not
            {
                Schema: 1, Version: PeriodicCalibrationPotencyPolicy.Version, Overrides: not null,
                Excluded: not null, VariableDamageStatuses.Length: > 0
            } || calibration.GameBuild != game.GameBuild)
            throw new InvalidDataException("Incompatible game and calibration resources.");

        var profiles = new Dictionary<uint, Profile?>();
        foreach (var row in game.Actions)
        {
            if (row is null || !Valid(row) || !profiles.TryAdd(row.Id, row))
                throw new InvalidDataException($"Invalid or duplicate game potency for {row?.Id}.");
        }
        foreach (var id in game.Unrated)
            if (id == 0 || !profiles.TryAdd(id, null))
                throw new InvalidDataException($"Invalid or duplicate unrated action {id}.");

        var adjusted = new HashSet<uint>();
        foreach (var row in calibration.Overrides)
        {
            if (row is null || !profiles.TryGetValue(row.Id, out var basis) || !adjusted.Add(row.Id))
                throw new InvalidDataException($"Unknown or duplicate calibration adjustment for {row?.Id}.");
            var merged = new Profile(row.Id, row.Primary ?? basis?.Primary ?? 0, row.Combo ?? basis?.Combo ?? 0,
                row.Secondary ?? basis?.Secondary ?? 0, row.SecondaryCombo ?? basis?.SecondaryCombo ?? 0);
            if (!Valid(merged) || merged == basis)
                throw new InvalidDataException($"Incomplete or redundant calibration adjustment for {row.Id}.");
            profiles[row.Id] = merged;
        }
        foreach (var id in calibration.Excluded)
        {
            if (!profiles.TryGetValue(id, out var basis) || basis is null || !adjusted.Add(id))
                throw new InvalidDataException($"Unknown, duplicate or redundant calibration exclusion {id}.");
            profiles[id] = null;
        }
        var statuses = calibration.VariableDamageStatuses.ToHashSet();
        if (statuses.Contains(0) || statuses.Count != calibration.VariableDamageStatuses.Length)
            throw new InvalidDataException("Invalid or duplicate variable damage status.");
        return new(profiles, statuses);
    }

    private static bool Valid(Profile p) => p.Id > 0 && Positive(p.Primary) && Positive(p.Combo) &&
        Positive(p.Secondary) && Positive(p.SecondaryCombo);
    private static bool Positive(double value) => value > 0 && double.IsFinite(value);
}
