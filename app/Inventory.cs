using System.Text.Json;

namespace Rootlet.App;

/// <summary>Owned counts, fed by the core's JSON lines. Item changes are absolute counts, so they replace.</summary>
public sealed class Inventory
{
    readonly Dictionary<int, int> counts = new();

    /// <summary>False until the login snapshot arrived: before that we know nothing, not even zeros.</summary>
    public bool Ready { get; private set; }

    /// <summary>Level and ascension phase of the characters the account owns. Read at login only: stale after an in-session level-up.</summary>
    public Dictionary<int, (int Level, int Ascension)> Avatars { get; } = new();

    public int Owned(int itemId) => counts.GetValueOrDefault(itemId);

    /// <returns>The avatar id when a single character changed (level-up or ascension), else null.</returns>
    public int? Apply(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var r = doc.RootElement;
        switch (r.GetProperty("type").GetString())
        {
            case "snapshot":
                counts.Clear();
                foreach (var i in r.GetProperty("items").EnumerateArray())
                    counts[i.GetProperty("id").GetInt32()] = i.GetProperty("count").GetInt32();
                Ready = true;
                break;
            case "avatars":
                Avatars.Clear();
                foreach (var a in r.GetProperty("avatars").EnumerateArray())
                    Avatars[a.GetProperty("id").GetInt32()] = (a.GetProperty("level").GetInt32(), a.GetProperty("ascension").GetInt32());
                break;
            case "avatar":
                var id = r.GetProperty("id").GetInt32();
                int? Opt(string name) => r.GetProperty(name) is { ValueKind: System.Text.Json.JsonValueKind.Number } n ? n.GetInt32() : null;
                var level = Opt("level");
                if (!Avatars.TryGetValue(id, out var old) && level == null) break; // unknown character and no level: nothing to show
                Avatars[id] = (level ?? old.Level, Opt("ascension") ?? old.Ascension);
                return id;
            case "item" when Ready: // a change before the snapshot would be overwritten by it anyway
                counts[r.GetProperty("id").GetInt32()] = r.GetProperty("count").GetInt32();
                break;
        }
        return null;
    }
}
