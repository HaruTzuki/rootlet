using Microsoft.Data.Sqlite;

namespace Rootlet.App;

/// <summary>Kind: "ascension" | "normal" | "skill" | "burst". Needs everything after From up to and including To.</summary>
public record Goal(string Kind, int From, int To);
public record Need(int ItemId, string Name, int Count, int Rarity);

/// <summary>Read-only view of rootlet.db (built by Rootlet.Builder).</summary>
public sealed class Catalog : IDisposable
{
    public const int SchemaVersion = 2;
    readonly SqliteConnection db;

    public Catalog(string path) : this(new SqliteConnection($"Data Source={path};Mode=ReadOnly")) { }

    public Catalog(SqliteConnection connection)
    {
        db = connection;
        if (db.State != System.Data.ConnectionState.Open) db.Open();
        var found = Query("SELECT value FROM Meta WHERE key='schema_version'", r => r.GetString(0)).FirstOrDefault();
        if (found != SchemaVersion.ToString())
            throw new InvalidOperationException($"rootlet.db schema {found} is not supported (need {SchemaVersion}); update the app.");
    }

    List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params (string, object)[] p)
    {
        using var c = db.CreateCommand();
        c.CommandText = sql;
        foreach (var (k, v) in p) c.Parameters.AddWithValue(k, v);
        using var r = c.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(read(r));
        return list;
    }

    public List<(int Id, string Name)> Characters() =>
        Query("SELECT id, name FROM Characters ORDER BY name", r => (r.GetInt32(0), r.GetString(1)));

    public List<Need> Needs(int characterId, IEnumerable<Goal> goals)
    {
        var total = new Dictionary<int, Need>();
        foreach (var g in goals.Where(g => g.To > g.From))
        {
            var table = g.Kind == "ascension" ? "AscensionCosts" : "TalentCosts";
            var step = g.Kind == "ascension" ? "phase" : "level";
            var kind = g.Kind == "ascension" ? "" : "AND talent=$k";
            var sql = $"SELECT i.id, i.name, SUM(x.count), i.rarity FROM {table} x JOIN Items i ON i.id=x.item_id " +
                      $"WHERE x.character_id=$c {kind} AND x.{step}>$f AND x.{step}<=$t GROUP BY i.id";
            var ps = new List<(string, object)> { ("$c", characterId), ("$f", g.From), ("$t", g.To) };
            if (kind != "") ps.Add(("$k", g.Kind));
            foreach (var n in Query(sql, r => new Need(r.GetInt32(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3)), ps.ToArray()))
                total[n.ItemId] = total.TryGetValue(n.ItemId, out var old) ? old with { Count = old.Count + n.Count } : n;
        }
        return total.Values.OrderBy(n => n.ItemId).ToList();
    }

    /// <summary>Loads the artifact tables whole (about 5000 small rows) so artifacts can be resolved without queries.</summary>
    public ArtifactData Artifacts() => new(
        Query("SELECT item_id, set_id, slot, rarity, name FROM ArtifactPieces", r => (r.GetInt32(0), (r.GetInt32(1), r.GetString(2), r.GetInt32(3), r.GetString(4))))
            .ToDictionary(x => x.Item1, x => x.Item2),
        Query("SELECT id, name FROM ArtifactSets", r => (r.GetInt32(0), r.GetString(1))).ToDictionary(x => x.Item1, x => x.Item2),
        Query("SELECT id, stat FROM ArtifactMainProps", r => (r.GetInt32(0), r.GetString(1))).ToDictionary(x => x.Item1, x => x.Item2),
        Query("SELECT id, stat, value FROM ArtifactRolls", r => (r.GetInt32(0), (r.GetString(1), r.GetDouble(2)))).ToDictionary(x => x.Item1, x => x.Item2));

    public void Dispose() => db.Dispose();
}
