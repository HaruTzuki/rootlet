namespace Rootlet.App;

/// <summary>What the core sends: ids only. <c>Rolls</c> has one id per roll (an upgrade adds one), <c>Hidden</c> is the
/// 4th substat of an artifact that started with 3 (it unlocks at level 4).</summary>
public record RawArtifact(long Guid, int Id, int Level, int Main, int[] Rolls, int[] Hidden, bool Locked);

/// <summary>A substat: the sum of its rolls. Percent stats are fractions (0.0408 = 4.08%).</summary>
public record Substat(string Stat, double Value, int Rolls);

/// <summary>An artifact with its ids translated (stats are game names without the FIGHT_PROP_ prefix, e.g. CRITICAL).</summary>
public record Artifact(long Guid, int ItemId, int SetId, string SetName, string Name, string Slot, int Rarity, int Level,
    string Main, IReadOnlyList<Substat> Subs, IReadOnlyList<Substat> Hidden, bool Locked);

/// <summary>"I want this artifact": every filled-in field must match. Null set/slot/main = any.
/// Needs at least <c>MinSubs</c> of <c>Subs</c> among the artifact's substats.</summary>
public record ArtifactRule(string Name, int? SetId, string? Slot, string? Main, IReadOnlyList<string> Subs, int MinSubs, int MinRarity = 5);

/// <summary>Yes = enough wanted substats already. Maybe = enough only if the hidden substat counts (it unlocks at level 4).</summary>
public enum Verdict { No, Maybe, Yes }
public record MatchResult(Verdict Verdict, int Count, int Potential);

public sealed class ArtifactData
{
    public static readonly string[] Slots = ["flower", "plume", "sands", "goblet", "circlet"];

    // Main stats each slot can roll. The game data lists a superset (no weights), so these are fixed here; checked against
    // the 2054 artifacts of a real inventory.
    static readonly string[] Common = ["HP_PERCENT", "ATTACK_PERCENT", "DEFENSE_PERCENT", "ELEMENT_MASTERY"];
    static readonly Dictionary<string, string[]> mainsBySlot = new()
    {
        ["flower"] = ["HP"],
        ["plume"] = ["ATTACK"],
        ["sands"] = [.. Common, "CHARGE_EFFICIENCY"],
        ["goblet"] = [.. Common, "PHYSICAL_ADD_HURT", "FIRE_ADD_HURT", "WATER_ADD_HURT", "ELEC_ADD_HURT", "ICE_ADD_HURT", "WIND_ADD_HURT", "ROCK_ADD_HURT", "GRASS_ADD_HURT"],
        ["circlet"] = [.. Common, "CRITICAL", "CRITICAL_HURT", "HEAL_ADD"],
    };

    readonly Dictionary<int, (int SetId, string Slot, int Rarity, string Name)> pieces;
    readonly Dictionary<int, string> mains;
    readonly Dictionary<int, (string Stat, double Value)> rolls;

    public IReadOnlyDictionary<int, string> Sets { get; }

    public ArtifactData(Dictionary<int, (int SetId, string Slot, int Rarity, string Name)> pieces, Dictionary<int, string> sets,
        Dictionary<int, string> mains, Dictionary<int, (string Stat, double Value)> rolls)
    {
        this.pieces = pieces;
        Sets = sets;
        this.mains = mains;
        this.rolls = rolls;
    }

    public static IReadOnlyList<string> AllowedMains(string slot) => mainsBySlot[slot];

    /// <summary>Substats an artifact can have: every roll stat except its own main stat.</summary>
    public IReadOnlyList<string> AllowedSubs(string? main) =>
        rolls.Values.Select(r => r.Stat).Distinct().Where(s => s != main).Order().ToList();

    /// <returns>Null when the item or main stat is unknown (the game is newer than rootlet.db).</returns>
    public Artifact? Resolve(RawArtifact raw)
    {
        if (!pieces.TryGetValue(raw.Id, out var piece) || !mains.TryGetValue(raw.Main, out var main)) return null;
        var subs = raw.Rolls.Where(rolls.ContainsKey).Select(id => rolls[id]).GroupBy(r => r.Stat)
            .Select(g => new Substat(g.Key, g.Sum(r => r.Value), g.Count())).ToList();
        var hidden = raw.Hidden.Where(rolls.ContainsKey).Select(id => new Substat(rolls[id].Stat, rolls[id].Value, 1)).ToList();
        return new Artifact(raw.Guid, raw.Id, piece.SetId, Sets.GetValueOrDefault(piece.SetId, "?"), piece.Name, piece.Slot,
            piece.Rarity, raw.Level, main, subs, hidden, raw.Locked);
    }

    /// <summary>Why a rule can never match (empty = fine). The editor uses this to stop impossible rules.</summary>
    public List<string> Problems(ArtifactRule rule)
    {
        var problems = new List<string>();
        if (rule.Slot != null && rule.Main != null && !mainsBySlot[rule.Slot].Contains(rule.Main))
            problems.Add($"A {rule.Slot} cannot have {Stats.Display(rule.Main)} as its main stat.");
        var wanted = rule.Subs.Distinct().ToList();
        var possible = wanted.Count(s => s != rule.Main && AllowedSubs(null).Contains(s));
        if (rule.Main != null && wanted.Contains(rule.Main))
            problems.Add($"{Stats.Display(rule.Main)} is the main stat, so it cannot also be a substat.");
        if (rule.MinSubs > possible)
            problems.Add($"Wants {rule.MinSubs} matching substats but only {possible} can ever match.");
        if (rule.MinSubs > 4) problems.Add("An artifact has at most 4 substats.");
        return problems;
    }

    /// <summary>The rule this artifact fits best (Yes beats Maybe, then more wanted substats), or null if it fits none.</summary>
    public static (ArtifactRule Rule, MatchResult Result)? BestMatch(IEnumerable<ArtifactRule> rules, Artifact a)
    {
        var best = rules.Select(r => (Rule: r, Result: Match(r, a))).Where(x => x.Result.Verdict != Verdict.No)
            .OrderByDescending(x => x.Result.Verdict).ThenByDescending(x => x.Result.Count).Cast<(ArtifactRule, MatchResult)?>().FirstOrDefault();
        return best;
    }

    public static MatchResult Match(ArtifactRule rule, Artifact a)
    {
        if (rule.SetId != null && rule.SetId != a.SetId || rule.Slot != null && rule.Slot != a.Slot ||
            rule.Main != null && rule.Main != a.Main || a.Rarity < rule.MinRarity)
            return new MatchResult(Verdict.No, 0, 0);
        var wanted = rule.Subs.Distinct().Where(s => s != a.Main).ToList();
        var count = wanted.Count(s => a.Subs.Any(x => x.Stat == s));
        var potential = count + wanted.Count(s => a.Hidden.Any(h => h.Stat == s) && a.Subs.All(x => x.Stat != s));
        var verdict = count >= rule.MinSubs ? Verdict.Yes : potential >= rule.MinSubs ? Verdict.Maybe : Verdict.No;
        return new MatchResult(verdict, count, potential);
    }
}

public static class Stats
{
    static readonly Dictionary<string, string> names = new()
    {
        ["HP"] = "HP", ["HP_PERCENT"] = "HP%", ["ATTACK"] = "ATK", ["ATTACK_PERCENT"] = "ATK%", ["DEFENSE"] = "DEF", ["DEFENSE_PERCENT"] = "DEF%",
        ["ELEMENT_MASTERY"] = "Elemental Mastery", ["CHARGE_EFFICIENCY"] = "Energy Recharge", ["CRITICAL"] = "CRIT Rate", ["CRITICAL_HURT"] = "CRIT DMG",
        ["HEAL_ADD"] = "Healing Bonus", ["PHYSICAL_ADD_HURT"] = "Physical DMG Bonus", ["FIRE_ADD_HURT"] = "Pyro DMG Bonus",
        ["WATER_ADD_HURT"] = "Hydro DMG Bonus", ["ELEC_ADD_HURT"] = "Electro DMG Bonus", ["ICE_ADD_HURT"] = "Cryo DMG Bonus",
        ["WIND_ADD_HURT"] = "Anemo DMG Bonus", ["ROCK_ADD_HURT"] = "Geo DMG Bonus", ["GRASS_ADD_HURT"] = "Dendro DMG Bonus",
    };

    public static string Display(string stat) => names.GetValueOrDefault(stat, stat);

    static readonly HashSet<string> flat = ["HP", "ATTACK", "DEFENSE", "ELEMENT_MASTERY"];

    public static bool IsPercent(string stat) => !flat.Contains(stat);

    /// <summary>"20.2%" for percent stats (the data stores 0.202), "19" for flat ones. Always with a dot, whatever the PC's language.</summary>
    public static string Format(string stat, double value) => !IsPercent(stat)
        ? value.ToString("0", System.Globalization.CultureInfo.InvariantCulture)
        : (value * 100).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "%";

    public static string SlotLabel(string slot) => char.ToUpperInvariant(slot[0]) + slot[1..];
}
