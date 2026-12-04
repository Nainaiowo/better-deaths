using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BetterDeaths.DamageParsing;
using Lumina;
using Lumina.Data;
using Lumina.Excel.Sheets;
using GameAction = Lumina.Excel.Sheets.Action;

if (args.Length != 4)
    throw new ArgumentException("Expected the sqpack directory, an action ID array, a catalog output, and an evidence output.");

const byte referenceLevel = 100;
var sqpack = Path.GetFullPath(args[0]);
var build = File.ReadAllText(Path.Combine(sqpack, "..", "ffxivgame.ver")).Trim();
using var game = new GameData(sqpack);
var actions = game.GetExcelSheet<GameAction>(Language.English) ?? throw new InvalidDataException("Missing Action sheet.");
var tooltips = game.GetExcelSheet<ActionTransient>(Language.English) ?? throw new InvalidDataException("Missing ActionTransient sheet.");
var jobSheet = game.GetExcelSheet<ClassJob>(Language.English) ?? throw new InvalidDataException("Missing ClassJob sheet.");
var jobs = jobSheet
    .Where(job => job.JobIndex > 0 && job.Role != 0).Select(job => (job.RowId,
        Category: typeof(ClassJobCategory).GetProperty(job.Abbreviation.ExtractText()))).ToArray();
var ids = JsonSerializer.Deserialize<uint[]>(File.ReadAllText(args[1]))!;
if (ids.Length == 0 || ids.Contains(0u) || ids.Distinct().Count() != ids.Length)
    throw new InvalidDataException("Expected unique, positive action IDs.");

var rows = new List<object>();
var fixedRows = new List<object>();
var unrated = new List<uint>();
var petSheet = game.GetExcelSheet<Pet>(Language.English) ?? throw new InvalidDataException("Missing Pet sheet.");
var summonCommands = actions.Where(a => !a.IsPvP && a.Name.ExtractText().StartsWith("Summon ", StringComparison.Ordinal)).ToArray();
foreach (var id in ids.Order())
{
    var action = actions.GetRowOrDefault(id);
    var description = tooltips.GetRowOrDefault(id)?.Description;
    var category = action?.ClassJobCategory.ValueNullable;
    var owners = jobs.Where(job => job.RowId == action?.ClassJob.RowId ||
        category.HasValue && job.Category?.GetValue(category.Value) is true).Select(job => job.RowId).ToArray();
    if (owners.Length == 0 && action.HasValue)
        owners = [action.Value.ClassJob.ValueNullable?.RowId ?? 0];
    var profiles = new List<(uint Job, uint TooltipId, byte Level, string Text, Finding Finding)>();
    if (action.HasValue && description.HasValue)
        foreach (var job in owners)
        {
            var text = ActionPotencyTextResolver.Resolve(description.Value, job, referenceLevel);
            var findingForHit = job == 0 && !text.StartsWith("Orders chocobo ", StringComparison.OrdinalIgnoreCase)
                ? new Finding(null, "No current player job for this action ID")
                : ReadProfile(text, action.Value);
            profiles.Add((job, id, referenceLevel, text, findingForHit));
        }
    // Salt and Darkness has a player activation and a separate damage action.
    // The former describes the damage. Both rows identify the same job, level and name.
    if (id == 25756 && action is { } groundHit && profiles.All(p => string.IsNullOrWhiteSpace(p.Text)) &&
        actions.GetRowOrDefault(25755) is { IsPvP: false } activation &&
        activation.Name.ExtractText() == groundHit.Name.ExtractText() &&
        activation.ClassJobCategory.RowId == groundHit.ClassJobCategory.RowId &&
        activation.ClassJobLevel == groundHit.ClassJobLevel && tooltips.GetRowOrDefault(activation.RowId) is { } groundTooltip)
    {
        var job = activation.ClassJob.RowId;
        var text = ActionPotencyTextResolver.Resolve(groundTooltip.Description, job, referenceLevel);
        profiles.Clear();
        profiles.Add((job, activation.RowId, referenceLevel, text, ReadProfile(text, groundHit)));
    }
    if (action is { } hit && profiles.All(p => string.IsNullOrWhiteSpace(p.Text)))
    {
        // Several pets share a move name across tiers. Link the actual hit through
        // Pet.Abilities, then require its pet name and named effect on the command.
        foreach (var pet in petSheet.Where(p => p.Abilities.Any(ability => ability.RowId == id)))
        foreach (var command in summonCommands)
        {
            var owner = command.ClassJob.RowId;
            var commandDescription = tooltips.GetRowOrDefault(command.RowId)?.Description;
            if (commandDescription is null || owner == 0 || owner == uint.MaxValue) continue;
            var petName = pet.Name.ExtractText();
            if (petName.Length == 0) continue;
            // Some early moves are replaced by a different named move as the pet levels.
            foreach (var level in new[] { referenceLevel, (byte)Math.Max(1, (int)hit.ClassJobLevel) }.Distinct())
            {
                var text = ActionPotencyTextResolver.Resolve(commandDescription.Value, owner, level);
                if (!text.StartsWith("Summons " + petName, StringComparison.OrdinalIgnoreCase)) continue;
                var effect = Regex.Match(text, "^" + Regex.Escape(hit.Name.ExtractText()) + @" Effect:\s*([^\n]+)",
                    RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);
                if (!effect.Success) continue;
                profiles.RemoveAll(p => string.IsNullOrWhiteSpace(p.Text));
                profiles.Add((owner, command.RowId, level, effect.Groups[1].Value, ReadProfile(effect.Groups[1].Value, hit)));
                break;
            }
        }
    }

    var evidence = profiles.Select(p => p.Finding).Distinct().ToArray();
    var finding = evidence.Length == 1 ? evidence[0] : new Finding(null,
        profiles.Count == 0 ? "No owning job or game tooltip" : "Different tooltips between jobs");
    if (finding.Profile is { Primary: > 0 } weights)
        fixedRows.Add(new { Id = id, weights.Primary, weights.Combo, weights.Secondary, weights.SecondaryCombo });
    else
        unrated.Add(id);
    rows.Add(new { Id = id, Name = action?.Name.ExtractText(), finding.Reason, finding.Profile,
        Sources = profiles.Select(p => new { p.Job, p.TooltipId, p.Level, p.Text }),
        LevelRanges = profiles.SelectMany(p => LevelRanges(p.Job, p.TooltipId, action!.Value, id)).ToArray() });
}

var options = new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" };
File.WriteAllText(args[2], JsonSerializer.Serialize(new { Schema = 1, GameBuild = build, ReferenceLevel = referenceLevel,
    Actions = fixedRows, Unrated = unrated }, options) + "\n");
File.WriteAllText(args[3], JsonSerializer.Serialize(new { GameBuild = build, ReferenceLevel = referenceLevel, Rows = rows }, options));

IEnumerable<LevelRange> LevelRanges(uint job, uint tooltipId, GameAction hit, uint hitId)
{
    var description = tooltips.GetRowOrDefault(tooltipId)?.Description;
    if (description is null) yield break;
    var start = Math.Max(1, (int)hit.ClassJobLevel);
    var petMove = tooltipId != hitId && petSheet.Any(p => p.Abilities.Any(a => a.RowId == hitId));
    string? previousText = null;
    Finding? previous = null;
    for (var level = start; level <= referenceLevel; level++)
    {
        var text = ActionPotencyTextResolver.Resolve(description.Value, job, (byte)level);
        if (text == previousText) continue;
        previousText = text;
        if (petMove)
            text = Regex.Match(text, "^" + Regex.Escape(hit.Name.ExtractText()) + @" Effect:\s*([^\n]+)",
                RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase).Groups[1].Value;
        var current = job == 0 && !text.StartsWith("Orders chocobo ", StringComparison.OrdinalIgnoreCase)
            ? new Finding(null, "No current player job for this action ID")
            : ReadProfile(text, hit);
        if (current == previous) continue;
        if (previous != null) yield return new(job, tooltipId, start, level - 1, previous);
        previous = current;
        start = level;
    }
    if (previous != null) yield return new(job, tooltipId, start, referenceLevel, previous);
}

static Finding ReadProfile(string text, GameAction action)
{
    if (string.IsNullOrWhiteSpace(text) || text.Contains('?'))
        return new(null, "Missing or unresolved tooltip");

    // A fixed reference cannot express an unobserved position or resource.
    if (Regex.IsMatch(text, @"\b(?:rear potency|flank potency|rear combo potency|flank combo potency|(?<!cure )potency (?:increases|varies|scales|is determined)|when executed from)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        return new(null, "Conditional hit excluded");

    if (text.StartsWith("Orders chocobo to deliver ", StringComparison.OrdinalIgnoreCase))
        text = "Delivers " + text["Orders chocobo to deliver ".Length..];
    else if (text.StartsWith("Orders ", StringComparison.OrdinalIgnoreCase))
        return new(null, "Pet command requires a separate hit identity");
    var directText = Regex.Split(text, @"^(?:Combo Bonus|Opo-opo Form Bonus):", RegexOptions.Multiline)[0];
    var parsed = ActionPotencyProfileParser.Parse(directText, true);
    if (parsed.DirectPotency is not > 0)
        return new(null, "No unambiguous direct potency");

    decimal? scale = null;
    var damageClause = directText.Split('\n')[0];
    var falloff = Regex.Match(damageClause, @"\b(?:for|to) the first enemy,? and (\d+)% less for all remaining enemies\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    if (falloff.Success)
    {
        var percent = int.Parse(falloff.Groups[1].Value, CultureInfo.InvariantCulture);
        if (percent is >= 0 and < 100) scale = (100m - percent) / 100m;
    }
    else if (parsed.SecondaryTargetMultiplier == 1 || action.CastType == 1 ||
        Regex.IsMatch(damageClause, @"\b(?:to all enemies (?:at a designated location|before you|in a cone before it)|all enemies standing in the corrupted earth)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) && !damageClause.Contains('%'))
    {
        // Single-target actions use the same reference in both target-index slots.
        scale = 1;
    }
    if (scale is null) return new(null, "Target scaling unresolved");
    var primary = (decimal)parsed.DirectPotency.Value;
    var combo = (decimal)(parsed.ComboPotency ?? parsed.DirectPotency.Value);
    return new(new(primary, combo, primary * scale.Value, combo * scale.Value), "Fixed game tooltip");
}

sealed record Weights(decimal Primary, decimal Combo, decimal Secondary, decimal SecondaryCombo);
sealed record Finding(Weights? Profile, string Reason);
sealed record LevelRange(uint Job, uint TooltipId, int From, int Through, Finding Finding);
