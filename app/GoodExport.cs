using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Rootlet.App;

/// <summary>The outcome of an export: the file text, what went in and what was left out (and why).</summary>
public record GoodResult(string Json, int Exported, List<string> Skipped);

/// <summary>Builds a GOOD file (the format Genshin Optimizer imports) from the artifacts we know. Artifacts only: we do not see
/// weapons or character builds. Keys follow GO's own lists (libs/gi/consts, MIT licence, (c) frzyc and contributors).</summary>
public static class GoodExport
{
    // GO's set keys. An unknown set key is NOT rejected by GO: it silently becomes the first set in its list, so a set missing
    // here (a brand-new one) is skipped with a message instead of being exported under a wrong name.
    static readonly HashSet<string> SetKeys =
    [
        "ADayCarvedFromRisingWinds", "Adventurer", "ArchaicPetra", "AubadeOfMorningstarAndMoon", "Berserker",
        "BlizzardStrayer", "BloodstainedChivalry", "BraveHeart", "CelestialGift", "CrimsonWitchOfFlames", "DeepwoodMemories",
        "DefendersWill", "DesertPavilionChronicle", "DisenchantmentInDeepShadow", "EchoesOfAnOffering", "EmblemOfSeveredFate",
        "FinaleOfTheDeepGalleries", "FlowerOfParadiseLost", "FragmentOfHarmonicWhimsy", "Gambler", "GildedDreams",
        "GladiatorsFinale", "GoldenTroupe", "HeartOfDepth", "HeartOfTheFurnace", "HuskOfOpulentDreams", "Instructor",
        "Lavawalker", "LongNightsOath", "LuckyDog", "MaidenBeloved", "MarechausseeHunter", "MartialArtist",
        "NightOfTheSkysUnveiling", "NighttimeWhispersInTheEchoingWoods", "NoblesseOblige", "NymphsDream", "ObsidianCodex",
        "OceanHuedClam", "PaleFlame", "PrayersForDestiny", "PrayersForIllumination", "PrayersForWisdom", "PrayersToSpringtime",
        "ResolutionOfSojourner", "RetracingBolide", "ScarletProof", "Scholar", "ScrollOfTheHeroOfCinderCity",
        "ShimenawasReminiscence", "SilkenMoonsSerenade", "SongOfDaysPast", "TenacityOfTheMillelith", "TheExile",
        "ThunderingFury", "Thundersoother", "TinyMiracle", "TravelingDoctor", "UnfinishedReverie", "VermillionHereafter",
        "ViridescentVenerer", "VourukashasGlow", "WanderersTroupe"
    ];

    static readonly Dictionary<string, string> StatKeys = new()
    {
        ["HP"] = "hp", ["HP_PERCENT"] = "hp_", ["ATTACK"] = "atk", ["ATTACK_PERCENT"] = "atk_", ["DEFENSE"] = "def", ["DEFENSE_PERCENT"] = "def_",
        ["ELEMENT_MASTERY"] = "eleMas", ["CHARGE_EFFICIENCY"] = "enerRech_", ["CRITICAL"] = "critRate_", ["CRITICAL_HURT"] = "critDMG_",
        ["HEAL_ADD"] = "heal_", ["PHYSICAL_ADD_HURT"] = "physical_dmg_", ["FIRE_ADD_HURT"] = "pyro_dmg_", ["WATER_ADD_HURT"] = "hydro_dmg_",
        ["ELEC_ADD_HURT"] = "electro_dmg_", ["ICE_ADD_HURT"] = "cryo_dmg_", ["WIND_ADD_HURT"] = "anemo_dmg_", ["ROCK_ADD_HURT"] = "geo_dmg_",
        ["GRASS_ADD_HURT"] = "dendro_dmg_",
    };

    /// <summary>"Gladiator's Finale" -> "GladiatorsFinale": no accents, apostrophes or punctuation, each word capitalised. Used for sets and characters.</summary>
    public static string GoKey(string name)
    {
        var plain = new string(name.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
        var words = plain.Replace("'", "").Replace("\u2019", "").Split(' ', '-', ',', '.', ':', '!', '?').Where(w => w != "");
        return string.Concat(words.Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }

    /// <summary>The character key GO uses for the "location" field. The Travelers are not in rootlet.db (their moves depend on the element).</summary>
    public static string CharacterKey(int avatarId, string? name) => avatarId is 10000005 or 10000007 ? "Traveler" : name == null ? "" : GoKey(name);

    // GO shows percentages as 4.7 (not 0.047) with one decimal, and flat stats as whole numbers, like the game does.
    static double Shown(string stat, double value) =>
        Stats.IsPercent(stat) ? Math.Round(value * 100, 1, MidpointRounding.AwayFromZero) : Math.Round(value, MidpointRounding.AwayFromZero);

    /// <param name="location">Character key wearing the artifact (by artifact guid), "" if nobody.</param>
    public static GoodResult Build(IEnumerable<Artifact> artifacts, Func<long, string> location)
    {
        var list = new List<object>();
        var skipped = new List<string>();
        int lowStars = 0;
        var unknownSets = new SortedDictionary<string, int>();
        foreach (var a in artifacts)
        {
            if (a.Rarity < 3) { lowStars++; continue; } // GO only supports 3 to 5 stars
            var set = GoKey(a.SetName);
            if (!SetKeys.Contains(set)) { unknownSets[a.SetName] = unknownSets.GetValueOrDefault(a.SetName) + 1; continue; }
            if (!StatKeys.TryGetValue(a.Main, out var main)) { skipped.Add($"{a.SetName} {a.Slot}: unknown main stat {a.Main}"); continue; }
            object Sub(Substat s) => new { key = StatKeys.GetValueOrDefault(s.Stat, ""), value = Shown(s.Stat, s.Value) };
            list.Add(new
            {
                setKey = set,
                slotKey = a.Slot,
                level = a.Level,
                rarity = a.Rarity,
                mainStatKey = main,
                location = location(a.Guid),
                @lock = a.Locked,
                substats = a.Subs.Select(Sub).ToList(),
                unactivatedSubstats = a.Hidden.Select(Sub).ToList(), // the 4th substat that unlocks at level 4
            });
        }
        if (lowStars > 0) skipped.Add($"{lowStars} artifacts with 1-2 stars (Genshin Optimizer does not support them)");
        foreach (var (name, count) in unknownSets) skipped.Add($"{count} from the set \"{name}\" (not known to Genshin Optimizer yet)");
        var json = JsonSerializer.Serialize(new { format = "GOOD", version = 3, source = "Rootlet", artifacts = list }, new JsonSerializerOptions { WriteIndented = true });
        return new GoodResult(json, list.Count, skipped);
    }
}
