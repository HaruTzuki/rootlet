// Rootlet.Builder: builds rootlet.db (SQLite) from Dimbreath's game data (GitLab animegamedata2).
//   dotnet run -- [out.db] [dataDir]
// dataDir (optional) = folder with already downloaded <Name>.json files + ref.txt; otherwise downloads latest.
// Everything is keyed by the game's item id (the same id the packets carry).
using System.Text.Json;
using Microsoft.Data.Sqlite;

const int SchemaVersion = 2;
const string Api = "https://gitlab.com/api/v4/projects/83871005/repository/commits?per_page=1";
const string Raw = "https://gitlab.com/Dimbreath/animegamedata2/-/raw/";

var outPath = args.ElementAtOrDefault(0) ?? "rootlet.db";
var dataDir = args.ElementAtOrDefault(1);
using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };

var gitRef = dataDir != null
    ? File.ReadAllText(Path.Combine(dataDir, "ref.txt")).Trim()
    : JsonDocument.Parse(await http.GetStringAsync(Api)).RootElement[0].GetProperty("id").GetString()!;

async Task<string> Read(string path) => dataDir != null
    ? File.ReadAllText(Path.Combine(dataDir, Path.GetFileName(path)))
    : await http.GetStringAsync($"{Raw}{gitRef}/{path}");
async Task<List<JsonElement>> Table(string name) =>
    JsonDocument.Parse(await Read($"ExcelBinOutput/{name}.json")).RootElement.EnumerateArray().ToList();

var text = JsonSerializer.Deserialize<Dictionary<string, string>>(await Read("TextMap/TextMap_MediumEN.json"))!;
var avatars = await Table("AvatarExcelConfigData");
var promotes = (await Table("AvatarPromoteExcelConfigData")).ToLookup(p => p.GetProperty("avatarPromoteId").GetInt32());
var depots = (await Table("AvatarSkillDepotExcelConfigData")).ToDictionary(d => d.GetProperty("id").GetInt32());
var skills = (await Table("AvatarSkillExcelConfigData")).ToDictionary(s => s.GetProperty("id").GetInt32());
var proud = (await Table("ProudSkillExcelConfigData")).ToLookup(p => p.GetProperty("proudSkillGroupId").GetInt32());
var materials = (await Table("MaterialExcelConfigData")).ToDictionary(m => m.GetProperty("id").GetInt32());
var relics = await Table("ReliquaryExcelConfigData");
var relicSets = await Table("ReliquarySetExcelConfigData");
var relicMains = await Table("ReliquaryMainPropExcelConfigData");
var relicRolls = await Table("ReliquaryAffixExcelConfigData");
var equipAffixes = (await Table("EquipAffixExcelConfigData")).GroupBy(e => e.GetProperty("id").GetInt32()).ToDictionary(g => g.Key, g => g.First());

string Name(JsonElement e) => text.GetValueOrDefault(e.GetProperty("nameTextMapHash").GetRawText(), "?");
// costItems is a fixed-size list padded with empty objects {}.
IEnumerable<(int Id, int Count)> Cost(JsonElement row) => row.GetProperty("costItems").EnumerateArray()
    .Where(c => c.TryGetProperty("id", out _)).Select(c => (c.GetProperty("id").GetInt32(), c.GetProperty("count").GetInt32()));

if (File.Exists(outPath)) File.Delete(outPath);
using var db = new SqliteConnection($"Data Source={outPath}");
db.Open();
using var tx = db.BeginTransaction();
void Exec(string sql, params (string, object)[] p)
{
    using var c = db.CreateCommand();
    c.Transaction = tx;
    c.CommandText = sql;
    foreach (var (k, v) in p) c.Parameters.AddWithValue(k, v);
    c.ExecuteNonQuery();
}

Exec("""
    CREATE TABLE Meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
    CREATE TABLE Items (id INTEGER PRIMARY KEY, name TEXT NOT NULL, rarity INTEGER NOT NULL);
    CREATE TABLE Characters (id INTEGER PRIMARY KEY, name TEXT NOT NULL, rarity INTEGER NOT NULL);
    -- cost to REACH `phase` (1..6) from the previous one
    CREATE TABLE AscensionCosts (character_id INTEGER NOT NULL, phase INTEGER NOT NULL, item_id INTEGER NOT NULL, count INTEGER NOT NULL,
        PRIMARY KEY (character_id, phase, item_id));
    -- talent: 'normal' | 'skill' | 'burst'; cost to REACH `level` (2..10) from level-1
    CREATE TABLE TalentCosts (character_id INTEGER NOT NULL, talent TEXT NOT NULL, level INTEGER NOT NULL, item_id INTEGER NOT NULL, count INTEGER NOT NULL,
        PRIMARY KEY (character_id, talent, level, item_id));
    -- artifacts (schema 2). Stats are the game's FIGHT_PROP_ names without the prefix (CRITICAL, HP_PERCENT, ...).
    CREATE TABLE ArtifactSets (id INTEGER PRIMARY KEY, name TEXT NOT NULL);
    -- slot: flower | plume | sands | goblet | circlet
    CREATE TABLE ArtifactPieces (item_id INTEGER PRIMARY KEY, set_id INTEGER NOT NULL, slot TEXT NOT NULL, rarity INTEGER NOT NULL, name TEXT NOT NULL);
    CREATE TABLE ArtifactMainProps (id INTEGER PRIMARY KEY, stat TEXT NOT NULL);
    -- one roll of a substat: the packet lists these ids, `value` is what the roll added (fraction for percent stats, e.g. 0.0408)
    CREATE TABLE ArtifactRolls (id INTEGER PRIMARY KEY, stat TEXT NOT NULL, value REAL NOT NULL);
    """);

var usedItems = new HashSet<int>();
var chars = 0;
foreach (var a in avatars)
{
    var id = a.GetProperty("id").GetInt32();
    if (id is < 10000002 or >= 10000900) continue; // 1000090x are duplicate/special entries, 11xxxxxx are test/NPC
    var depot = depots[a.GetProperty("skillDepotId").GetInt32()];
    // Traveler: the depot depends on the chosen element and has no burst here. shortcut: skipped in v1, add per-element depots later.
    if (!depot.TryGetProperty("energySkill", out var burst)) continue;
    var ascension = promotes[a.GetProperty("avatarPromoteId").GetInt32()]
        .Where(p => p.TryGetProperty("promoteLevel", out _))
        .SelectMany(p => Cost(p).Select(c => (Phase: p.GetProperty("promoteLevel").GetInt32(), c.Id, c.Count))).ToList();
    if (ascension.Count == 0) continue; // e.g. Manekin: nothing to upgrade

    var rarity = a.GetProperty("qualityType").GetString()!.StartsWith("QUALITY_ORANGE") ? 5 : 4;
    Exec("INSERT INTO Characters VALUES ($i,$n,$r)", ("$i", id), ("$n", Name(a)), ("$r", rarity));
    foreach (var (phase, item, count) in ascension)
    {
        Exec("INSERT INTO AscensionCosts VALUES ($c,$p,$i,$n)", ("$c", id), ("$p", phase), ("$i", item), ("$n", count));
        usedItems.Add(item);
    }

    var skillIds = depot.GetProperty("skills").EnumerateArray().Select(s => s.GetInt32()).ToList();
    var talents = new[] { ("normal", skillIds[0]), ("skill", skillIds[1]), ("burst", burst.GetInt32()) };
    foreach (var (talent, skillId) in talents)
    {
        if (!skills.TryGetValue(skillId, out var skill) || !skill.TryGetProperty("proudSkillGroupId", out var group)) continue;
        foreach (var row in proud[group.GetInt32()])
            foreach (var (item, count) in Cost(row))
            {
                Exec("INSERT INTO TalentCosts VALUES ($c,$t,$l,$i,$n)",
                    ("$c", id), ("$t", talent), ("$l", row.GetProperty("level").GetInt32()), ("$i", item), ("$n", count));
                usedItems.Add(item);
            }
    }
    chars++;
}

foreach (var item in usedItems) // only items that appear in some cost
{
    var m = materials[item];
    Exec("INSERT INTO Items VALUES ($i,$n,$r)", ("$i", item), ("$n", Name(m)), ("$r", m.TryGetProperty("rankLevel", out var r) ? r.GetInt32() : 0));
}
// Artifacts. A set without an equipAffixId has no readable name here: skipped, with its pieces.
const string Prefix = "FIGHT_PROP_";
string Stat(JsonElement e) => e.GetProperty("propType").GetString()![Prefix.Length..];
var slots = new Dictionary<string, string> { ["EQUIP_BRACER"] = "flower", ["EQUIP_NECKLACE"] = "plume", ["EQUIP_SHOES"] = "sands", ["EQUIP_RING"] = "goblet", ["EQUIP_DRESS"] = "circlet" };
var setIds = new HashSet<int>();
foreach (var set in relicSets)
{
    if (!set.TryGetProperty("equipAffixId", out var affix) || !equipAffixes.TryGetValue(affix.GetInt32(), out var row)) continue;
    var id = set.GetProperty("setId").GetInt32();
    Exec("INSERT INTO ArtifactSets VALUES ($i,$n)", ("$i", id), ("$n", Name(row)));
    setIds.Add(id);
}
foreach (var piece in relics)
{
    if (!piece.TryGetProperty("setId", out var sid) || !setIds.Contains(sid.GetInt32())) continue; // test/placeholder items have no set
    Exec("INSERT INTO ArtifactPieces VALUES ($i,$s,$l,$r,$n)", ("$i", piece.GetProperty("id").GetInt32()), ("$s", sid.GetInt32()),
        ("$l", slots[piece.GetProperty("equipType").GetString()!]), ("$r", piece.GetProperty("rankLevel").GetInt32()), ("$n", Name(piece)));
}
foreach (var m in relicMains) Exec("INSERT INTO ArtifactMainProps VALUES ($i,$s)", ("$i", m.GetProperty("id").GetInt32()), ("$s", Stat(m)));
// The affix table also holds depots no artifact uses (debug stats like ADD_HURT): keep only the depots real pieces point to.
var usedDepots = relics.Where(p => p.TryGetProperty("setId", out var sid) && setIds.Contains(sid.GetInt32()))
    .Select(p => p.GetProperty("appendPropDepotId").GetInt32()).ToHashSet();
foreach (var r in relicRolls.Where(r => usedDepots.Contains(r.GetProperty("depotId").GetInt32()))) Exec("INSERT INTO ArtifactRolls VALUES ($i,$s,$v)", ("$i", r.GetProperty("id").GetInt32()), ("$s", Stat(r)), ("$v", r.GetProperty("propValue").GetDouble()));

Exec("INSERT INTO Meta VALUES ('schema_version',$v),('source_commit',$c),('built_at',$t)",
    ("$v", SchemaVersion.ToString()), ("$c", gitRef), ("$t", DateTime.UtcNow.ToString("o")));
tx.Commit();

// Self-check: a broken game-data format must fail loudly, not ship an empty/garbled db.
long Scalar(string sql) { using var c = db.CreateCommand(); c.CommandText = sql; return (long)c.ExecuteScalar()!; }
if (chars < 50) throw new Exception($"only {chars} characters: game data format changed?");
if (Scalar("SELECT COUNT(*) FROM Items WHERE name='?'") > 0) throw new Exception("items without a name");
if (Scalar("SELECT COUNT(*) FROM TalentCosts") == 0) throw new Exception("no talent costs");
if (Scalar("SELECT COUNT(*) FROM ArtifactSets") < 30) throw new Exception("too few artifact sets: game data format changed?");
if (Scalar("SELECT COUNT(*) FROM ArtifactPieces WHERE name='?'") > 0) throw new Exception("artifact pieces without a name");
if (Scalar("SELECT COUNT(*) FROM ArtifactPieces WHERE rarity=5") == 0 || Scalar("SELECT COUNT(*) FROM ArtifactRolls") == 0) throw new Exception("no artifact pieces/rolls");
if (Scalar("SELECT COUNT(DISTINCT stat) FROM ArtifactRolls") is < 8 or > 12) throw new Exception("unexpected number of substat kinds: game data format changed?");
Console.WriteLine($"{outPath}: {chars} characters, {Scalar("SELECT COUNT(*) FROM Items")} items, " +
    $"{Scalar("SELECT COUNT(*) FROM AscensionCosts")} ascension rows, {Scalar("SELECT COUNT(*) FROM TalentCosts")} talent rows, " +
    $"{Scalar("SELECT COUNT(*) FROM ArtifactSets")} artifact sets, {Scalar("SELECT COUNT(*) FROM ArtifactPieces")} pieces, commit {gitRef[..8]}");
