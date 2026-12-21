using Microsoft.Data.Sqlite;
using Rootlet.App;

namespace Rootlet.Tests;

public class ArtifactTests
{
    // Real ids and values from the game data / a real drop: a 5-star Obsidian Codex goblet, main DEF%,
    // rolls ATK 19.45, ATK% 4.66%, CRIT Rate 3.5%, hidden 4th substat HP% 4.08%.
    const int Goblet = 38513, Circlet = 51332, Flower = 40001;

    static ArtifactData Data()
    {
        var db = new SqliteConnection("Data Source=:memory:");
        db.Open();
        using var c = db.CreateCommand();
        c.CommandText = """
            CREATE TABLE Meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE ArtifactSets (id INTEGER PRIMARY KEY, name TEXT NOT NULL);
            CREATE TABLE ArtifactPieces (item_id INTEGER PRIMARY KEY, set_id INTEGER NOT NULL, slot TEXT NOT NULL, rarity INTEGER NOT NULL, name TEXT NOT NULL);
            CREATE TABLE ArtifactMainProps (id INTEGER PRIMARY KEY, stat TEXT NOT NULL);
            CREATE TABLE ArtifactRolls (id INTEGER PRIMARY KEY, stat TEXT NOT NULL, value REAL NOT NULL);
            INSERT INTO Meta VALUES ('schema_version','2');
            INSERT INTO ArtifactSets VALUES (15038,'Obsidian Codex'),(10001,'Resolution of Sojourner');
            INSERT INTO ArtifactPieces VALUES (38513,15038,'goblet',5,'Pre-Banquet of the Contenders'),(51332,10001,'circlet',3,'Crown of Parting'),
                (40001,15038,'flower',5,'Test Flower');
            INSERT INTO ArtifactMainProps VALUES (15006,'DEFENSE_PERCENT'),(13007,'CRITICAL'),(13008,'CRITICAL_HURT'),(10001,'HP');
            INSERT INTO ArtifactRolls VALUES (501054,'ATTACK',19.45),(501062,'ATTACK_PERCENT',0.0466),(501203,'CRITICAL',0.035),(501204,'CRITICAL',0.0389),
                (501031,'HP_PERCENT',0.0408),(501221,'CRITICAL_HURT',0.0544),(501231,'CHARGE_EFFICIENCY',0.0453);
            """;
        c.ExecuteNonQuery();
        using var cat = new Catalog(db);
        return cat.Artifacts();
    }

    static readonly RawArtifact Drop = new(1, Goblet, 0, 15006, [501054, 501062, 501203], [501031], false);

    static ArtifactRule Rule(string[] subs, int min, string? main = null, string? slot = null, int? set = null, int rarity = 5) =>
        new("test", set, slot, main, subs, min, rarity);

    [Fact]
    public void Real_drop_resolves_to_set_slot_main_and_substats()
    {
        var a = Data().Resolve(Drop)!;
        Assert.Equal(("Obsidian Codex", "goblet", 5, "DEFENSE_PERCENT"), (a.SetName, a.Slot, a.Rarity, a.Main));
        Assert.Equal(["ATTACK", "ATTACK_PERCENT", "CRITICAL"], a.Subs.Select(s => s.Stat));
        Assert.Equal(["HP_PERCENT"], a.Hidden.Select(h => h.Stat));
    }

    [Fact]
    public void Several_rolls_of_one_stat_are_summed_and_counted()
    {
        var a = Data().Resolve(Drop with { Level = 8, Rolls = [501203, 501062, 501204], Hidden = [] })!;
        var crit = a.Subs.Single(s => s.Stat == "CRITICAL");
        Assert.Equal(2, crit.Rolls);
        Assert.Equal(0.035 + 0.0389, crit.Value, 6);
    }

    [Fact]
    public void Unknown_item_or_main_stat_is_not_resolved()
    {
        var data = Data();
        Assert.Null(data.Resolve(Drop with { Id = 99 }));
        Assert.Null(data.Resolve(Drop with { Main = 99 }));
        Assert.NotNull(data.Resolve(Drop with { Rolls = [501054, 424242] })); // an unknown roll is skipped, not fatal
    }

    [Fact]
    public void Rule_is_yes_when_enough_wanted_substats_are_present()
    {
        var a = Data().Resolve(Drop)!;
        var r = ArtifactData.Match(Rule(["CRITICAL", "ATTACK_PERCENT", "CRITICAL_HURT"], 2), a);
        Assert.Equal((Verdict.Yes, 2, 2), (r.Verdict, r.Count, r.Potential));
    }

    [Fact]
    public void Hidden_substat_makes_it_maybe_not_yes()
    {
        var a = Data().Resolve(Drop)!;
        var r = ArtifactData.Match(Rule(["CRITICAL", "ATTACK_PERCENT", "HP_PERCENT"], 3), a); // HP% is only the hidden 4th
        Assert.Equal((Verdict.Maybe, 2, 3), (r.Verdict, r.Count, r.Potential));
        Assert.Equal(Verdict.No, ArtifactData.Match(Rule(["CRITICAL", "CRITICAL_HURT", "HP_PERCENT"], 3), a).Verdict); // CD is nowhere
    }

    [Fact]
    public void Set_slot_main_and_rarity_must_all_match()
    {
        var data = Data();
        var a = data.Resolve(Drop)!;
        var subs = new[] { "CRITICAL" };
        Assert.Equal(Verdict.Yes, ArtifactData.Match(Rule(subs, 1, "DEFENSE_PERCENT", "goblet", 15038), a).Verdict);
        Assert.Equal(Verdict.No, ArtifactData.Match(Rule(subs, 1, "HP_PERCENT"), a).Verdict);
        Assert.Equal(Verdict.No, ArtifactData.Match(Rule(subs, 1, slot: "circlet"), a).Verdict);
        Assert.Equal(Verdict.No, ArtifactData.Match(Rule(subs, 1, set: 10001), a).Verdict);
        var lowStar = data.Resolve(new RawArtifact(2, Circlet, 0, 13007, [501203], [], false))!; // 3-star
        Assert.Equal(Verdict.No, ArtifactData.Match(Rule(subs, 0), lowStar).Verdict);
        Assert.Equal(Verdict.Yes, ArtifactData.Match(Rule(subs, 0, rarity: 3), lowStar).Verdict);
    }

    [Fact]
    public void Wanted_substat_equal_to_the_main_stat_never_counts()
    {
        var crown = Data().Resolve(new RawArtifact(3, Circlet, 0, 13007, [501204, 501221, 501231], [], false))!;
        var r = ArtifactData.Match(Rule(["CRITICAL", "CRITICAL_HURT", "CHARGE_EFFICIENCY"], 3, rarity: 3), crown);
        Assert.Equal(2, r.Count); // CRIT Rate is the main stat here, so only CD and ER count
        Assert.Equal(Verdict.No, r.Verdict);
    }

    [Fact]
    public void Impossible_rules_are_reported()
    {
        var data = Data();
        Assert.Empty(data.Problems(Rule(["CRITICAL_HURT", "CHARGE_EFFICIENCY"], 2, "CRITICAL", "circlet")));
        Assert.NotEmpty(data.Problems(Rule(["CRITICAL_HURT"], 1, "ATTACK_PERCENT", "flower"))); // a flower is always HP
        Assert.NotEmpty(data.Problems(Rule(["CRITICAL", "CRITICAL_HURT"], 1, "CRITICAL", "circlet"))); // main stat as substat
        Assert.NotEmpty(data.Problems(Rule(["CRITICAL", "CRITICAL_HURT", "CHARGE_EFFICIENCY"], 3, "CRITICAL"))); // only 2 can match
        Assert.NotEmpty(data.Problems(Rule(["CRITICAL"], 5)));
    }

    [Fact]
    public void Main_stats_per_slot_follow_the_game_and_substats_exclude_the_main()
    {
        Assert.Equal(["HP"], ArtifactData.AllowedMains("flower"));
        Assert.Equal(["ATTACK"], ArtifactData.AllowedMains("plume"));
        Assert.Equal((5, 12, 7), (ArtifactData.AllowedMains("sands").Count, ArtifactData.AllowedMains("goblet").Count, ArtifactData.AllowedMains("circlet").Count));
        var subs = Data().AllowedSubs("CRITICAL");
        Assert.DoesNotContain("CRITICAL", subs);
        Assert.Contains("CRITICAL_HURT", subs);
    }

    [Fact]
    public void Best_match_prefers_yes_over_maybe_and_returns_null_when_nothing_fits()
    {
        var a = Data().Resolve(Drop)!; // goblet, DEF% main; ATK%, CRIT Rate known; HP% hidden
        var maybe = Rule(["CRITICAL", "ATTACK_PERCENT", "HP_PERCENT"], 3) with { Name = "maybe" };
        var yes = Rule(["CRITICAL"], 1) with { Name = "yes" };
        var other = Rule(["CRITICAL"], 1, slot: "circlet") with { Name = "other" };
        Assert.Equal("yes", ArtifactData.BestMatch([maybe, yes], a)!.Value.Rule.Name);
        Assert.Equal("maybe", ArtifactData.BestMatch([other, maybe], a)!.Value.Rule.Name);
        Assert.Null(ArtifactData.BestMatch([other], a));
        Assert.Null(ArtifactData.BestMatch([], a));
    }

    [Fact]
    public void Stat_values_are_formatted_as_the_game_shows_them()
    {
        Assert.Equal("20.2%", Stats.Format("CRITICAL_HURT", 0.202));
        Assert.Equal("4.1%", Stats.Format("HP_PERCENT", 0.0408));
        Assert.Equal("19", Stats.Format("ATTACK", 19.45));
        Assert.Equal("Circlet", Stats.SlotLabel("circlet"));
    }

    [Fact]
    public void Rules_survive_the_settings_file_and_old_files_have_none()
    {
        var rule = new ArtifactRule("Crit circlet", 15038, "circlet", "CRITICAL", ["CRITICAL_HURT", "CHARGE_EFFICIENCY"], 2, 4);
        var json = System.Text.Json.JsonSerializer.Serialize(new AppSettings(Rules: [rule]));
        var back = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json)!.Rules!.Single();
        Assert.Equal((rule.Name, rule.SetId, rule.Slot, rule.Main, rule.MinSubs, rule.MinRarity), (back.Name, back.SetId, back.Slot, back.Main, back.MinSubs, back.MinRarity));
        Assert.Equal(rule.Subs, back.Subs);
        var old = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"Modifiers\":6,\"Key\":79}")!; // a file from before rules
        Assert.Null(old.Rules);
        Assert.True(old.ArtifactToasts); // pop-ups default to on
    }

    [Fact]
    public void Go_keys_drop_punctuation_and_accents()
    {
        Assert.Equal("GladiatorsFinale", GoodExport.GoKey("Gladiator's Finale"));
        Assert.Equal("MarechausseeHunter", GoodExport.GoKey("Maréchaussée Hunter"));
        Assert.Equal("OceanHuedClam", GoodExport.GoKey("Ocean-Hued Clam"));
        Assert.Equal("NighttimeWhispersInTheEchoingWoods", GoodExport.GoKey("Nighttime Whispers in the Echoing Woods"));
        Assert.Equal("KamisatoAyaka", GoodExport.CharacterKey(10000002, "Kamisato Ayaka"));
        Assert.Equal("Traveler", GoodExport.CharacterKey(10000007, null));
        Assert.Equal("", GoodExport.CharacterKey(99, null));
    }

    [Fact]
    public void Real_drop_exports_as_a_good_artifact()
    {
        var a = Data().Resolve(Drop)!;
        var result = GoodExport.Build([a], _ => "Nahida");
        Assert.Equal((1, 0), (result.Exported, result.Skipped.Count));
        using var doc = System.Text.Json.JsonDocument.Parse(result.Json);
        var root = doc.RootElement;
        Assert.Equal(("GOOD", 3, "Rootlet"), (root.GetProperty("format").GetString(), root.GetProperty("version").GetInt32(), root.GetProperty("source").GetString()));
        var art = root.GetProperty("artifacts")[0];
        Assert.Equal(("ObsidianCodex", "goblet", 0, 5, "def_", "Nahida", false),
            (art.GetProperty("setKey").GetString(), art.GetProperty("slotKey").GetString(), art.GetProperty("level").GetInt32(),
             art.GetProperty("rarity").GetInt32(), art.GetProperty("mainStatKey").GetString(), art.GetProperty("location").GetString(), art.GetProperty("lock").GetBoolean()));
        // Values as the game shows them: flat = whole number, percent = one decimal in percent units.
        string Subs(string name) => string.Join(" ", art.GetProperty(name).EnumerateArray().Select(s => $"{s.GetProperty("key").GetString()}={s.GetProperty("value").GetDouble().ToString(System.Globalization.CultureInfo.InvariantCulture)}"));
        Assert.Equal("atk=19 atk_=4.7 critRate_=3.5", Subs("substats")); // ATK 19.45, ATK% 0.0466, CRIT 0.035
        Assert.Equal("hp_=4.1", Subs("unactivatedSubstats"));
    }

    [Fact]
    public void Unknown_sets_and_low_star_artifacts_are_left_out_and_reported()
    {
        var data = Data();
        var ok = data.Resolve(Drop)!;
        var newSet = ok with { Guid = 2, SetName = "Brand New Set" };
        var oneStar = ok with { Guid = 3, Rarity = 1 };
        var result = GoodExport.Build([ok, newSet, newSet with { Guid = 4 }, oneStar], _ => "");
        Assert.Equal(1, result.Exported);
        Assert.Contains(result.Skipped, m => m.StartsWith("2 from the set \"Brand New Set\""));
        Assert.Contains(result.Skipped, m => m.StartsWith("1 artifacts with 1-2 stars"));
    }

    [Fact]
    public void Inventory_knows_who_wears_what_from_the_login_list()
    {
        var inv = new Inventory();
        inv.Apply("""{"type":"avatars","avatars":[{"id":10000002,"level":90,"ascension":6,"equip":[3367725109954972847,7]},{"id":10000003,"level":1,"ascension":0}]}""");
        Assert.Equal(10000002, inv.Equipped[3367725109954972847]);
        Assert.Equal(2, inv.Equipped.Count); // an avatar without "equip" (older core) adds nothing
    }

    [Fact]
    public void Inventory_applies_upgrades_without_a_drop_and_removes_consumed_artifacts()
    {
        var inv = new Inventory();
        var drops = 0;
        var changes = 0;
        inv.ArtifactDropped += _ => drops++;
        inv.ArtifactsChanged += () => changes++;
        inv.Apply("""{"type":"snapshot","items":[]}""");
        inv.Apply("""{"type":"artifacts","artifacts":[{"guid":5,"id":77513,"level":0,"main":15004,"rolls":[501241,501081,501231],"hidden":[501224],"locked":true},{"guid":6,"id":63351,"level":0,"main":10004,"rolls":[],"hidden":[],"locked":false}]}""");
        inv.Apply("""{"type":"artifact","guid":5,"id":77513,"level":4,"main":15004,"rolls":[501241,501081,501231,501224],"hidden":[],"locked":true}""");
        Assert.Equal(0, drops); // an upgrade is not a drop (no pop-up)
        Assert.Equal(4, inv.Artifacts[5].Level);
        Assert.Empty(inv.Artifacts[5].Hidden);
        var before = changes;
        inv.Apply("""{"type":"artifacts_removed","guids":[6,999]}"""); // 999 is not an artifact: ignored
        Assert.False(inv.Artifacts.ContainsKey(6));
        Assert.Single(inv.Artifacts);
        Assert.Equal(before + 1, changes);
        inv.Apply("""{"type":"artifacts_removed","guids":[999]}""");
        Assert.Equal(before + 1, changes); // nothing removed, nothing to refresh
    }

    [Fact]
    public void Inventory_follows_equip_swaps_and_lock_changes()
    {
        var inv = new Inventory();
        inv.Apply("""{"type":"snapshot","items":[]}""");
        inv.Apply("""{"type":"avatars","avatars":[{"id":1,"level":90,"ascension":6,"equip":[10]},{"id":2,"level":90,"ascension":6,"equip":[20]}]}""");
        inv.Apply("""{"type":"artifacts","artifacts":[{"guid":10,"id":46513,"level":20,"main":15004,"rolls":[],"hidden":[],"locked":true}]}""");
        inv.Apply("""{"type":"equip","guid":10,"avatar":2}""");
        inv.Apply("""{"type":"equip","guid":20,"avatar":1}""");
        Assert.Equal(2, inv.Equipped[10]);
        Assert.Equal(1, inv.Equipped[20]);
        inv.Apply("""{"type":"artifact_lock","guid":10,"locked":false}""");
        Assert.False(inv.Artifacts[10].Locked);
        inv.Apply("""{"type":"artifact_lock","guid":999,"locked":true}"""); // not an artifact we know: ignored
        Assert.Single(inv.Artifacts);
    }

    [Fact]
    public void Inventory_keeps_artifacts_by_guid_and_reports_only_new_drops()
    {
        var inv = new Inventory();
        var drops = new List<RawArtifact>();
        inv.ArtifactDropped += drops.Add;
        var changes = 0;
        inv.ArtifactsChanged += () => changes++;
        const string one = """{"type":"artifact","guid":3367725109954972847,"id":38513,"level":0,"main":15006,"rolls":[501054],"hidden":[501031],"locked":false}""";
        inv.Apply(one); // before the login snapshot: ignored
        Assert.Empty(inv.Artifacts);
        inv.Apply("""{"type":"snapshot","items":[]}""");
        inv.Apply("""{"type":"artifacts","artifacts":[{"guid":5,"id":38513,"level":20,"main":15006,"rolls":[501054,501062],"hidden":[],"locked":true}]}""");
        Assert.Empty(drops); // the login list is not a "drop"
        Assert.True(inv.Artifacts[5].Locked);
        inv.Apply(one);
        Assert.Equal(3367725109954972847, Assert.Single(drops).Guid); // fits a long
        Assert.Equal(2, inv.Artifacts.Count);
        Assert.Equal(2, changes); // the login list and the drop, not the ignored early drop
        inv.Apply("""{"type":"artifacts","artifacts":[]}"""); // relogin replaces the list
        Assert.Empty(inv.Artifacts);
    }

    [Fact]
    public void Inventory_remembers_when_the_server_stream_stalls()
    {
        var inv = new Inventory();
        inv.Apply("{\"type\":\"stalled\"}");
        Assert.True(inv.Stalled);
        inv.Apply("{\"type\":\"recovered\"}");
        Assert.False(inv.Stalled);
    }
}
