using Microsoft.Data.Sqlite;
using Rootlet.App;

namespace Rootlet.Tests;

public class CoreTests
{
    static Catalog SampleCatalog()
    {
        var db = new SqliteConnection("Data Source=:memory:");
        db.Open();
        using var c = db.CreateCommand();
        c.CommandText = """
            CREATE TABLE Meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE Items (id INTEGER PRIMARY KEY, name TEXT NOT NULL, rarity INTEGER NOT NULL);
            CREATE TABLE Characters (id INTEGER PRIMARY KEY, name TEXT NOT NULL, rarity INTEGER NOT NULL);
            CREATE TABLE AscensionCosts (character_id INT, phase INT, item_id INT, count INT);
            CREATE TABLE TalentCosts (character_id INT, talent TEXT, level INT, item_id INT, count INT);
            INSERT INTO Meta VALUES ('schema_version','2');
            INSERT INTO Items VALUES (1,'Flower',1),(2,'Book',2);
            INSERT INTO Characters VALUES (7,'Test',5);
            INSERT INTO AscensionCosts VALUES (7,1,1,3),(7,2,1,10),(7,3,1,20);
            INSERT INTO TalentCosts VALUES (7,'skill',2,2,3),(7,'skill',3,2,2),(7,'burst',2,2,100);
            """;
        c.ExecuteNonQuery();
        return new Catalog(db);
    }

    [Fact]
    public void Needs_sums_only_the_selected_range_and_goals()
    {
        using var cat = SampleCatalog();
        var needs = cat.Needs(7, [new Goal("ascension", 1, 3), new Goal("skill", 1, 3), new Goal("burst", 5, 5)]);
        Assert.Equal(30, needs.Single(n => n.Name == "Flower").Count); // phases 2+3
        Assert.Equal(5, needs.Single(n => n.Name == "Book").Count);    // skill 2+3 only, burst empty range
    }

    [Fact]
    public void Wrong_schema_version_is_refused()
    {
        var db = new SqliteConnection("Data Source=:memory:");
        db.Open();
        using var c = db.CreateCommand();
        c.CommandText = "CREATE TABLE Meta (key TEXT, value TEXT); INSERT INTO Meta VALUES ('schema_version','99');";
        c.ExecuteNonQuery();
        Assert.Throws<InvalidOperationException>(() => new Catalog(db));
    }

    [Fact]
    public void Inventory_ignores_changes_before_snapshot_then_replaces_counts()
    {
        var inv = new Inventory();
        inv.Apply("""{"type":"item","id":5,"count":9}""");
        Assert.False(inv.Ready);
        inv.Apply("""{"type":"snapshot","items":[{"id":5,"count":4},{"id":6,"count":1}]}""");
        Assert.Equal(4, inv.Owned(5));
        inv.Apply("""{"type":"item","id":5,"count":3}""");  // spent one: absolute count goes down
        Assert.Equal(3, inv.Owned(5));
        inv.Apply("""{"type":"snapshot","items":[{"id":6,"count":2}]}"""); // relogin replaces everything
        Assert.Equal(0, inv.Owned(5));
    }

    [Fact]
    public void Avatars_line_gives_level_and_ascension()
    {
        var inv = new Inventory();
        inv.Apply("""{"type":"avatars","avatars":[{"id":10000002,"level":80,"ascension":5}]}""");
        Assert.Equal((80, 5), inv.Avatars[10000002]);
        Assert.False(inv.Avatars.ContainsKey(10000003));
    }

    [Fact]
    public void Hotkey_text_lists_modifiers_then_key()
    {
        Assert.Equal("Ctrl+Shift+O", HotkeySetting.Default.ToString());
        Assert.Equal("Alt+F1", new HotkeySetting(1, 0x70).ToString());
    }

    [Fact]
    public void Old_settings_file_with_only_the_hotkey_still_loads()
    {
        var s = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"Modifiers\":1,\"Key\":112}")!;
        Assert.Equal("Alt+F1", s.Hotkey.ToString());
        Assert.True(s.ShowStatus); // new option defaults to on
    }

    [Fact]
    public void Avatar_update_changes_only_the_given_fields()
    {
        var inv = new Inventory();
        inv.Apply("""{"type":"avatars","avatars":[{"id":7,"level":1,"ascension":0}]}""");
        Assert.Equal(7, inv.Apply("""{"type":"avatar","id":7,"level":20,"ascension":null}"""));
        Assert.Equal((20, 0), inv.Avatars[7]);
        inv.Apply("""{"type":"avatar","id":7,"level":null,"ascension":1}""");
        Assert.Equal((20, 1), inv.Avatars[7]);
        Assert.Null(inv.Apply("""{"type":"avatar","id":99,"level":null,"ascension":1}""")); // never seen: ignored
        Assert.False(inv.Avatars.ContainsKey(99));
    }
}
