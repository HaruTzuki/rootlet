using System.Text.Json;

namespace Rootlet.App;

/// <summary>Owned counts, fed by the core's JSON lines. Item changes are absolute counts, so they replace.</summary>
public sealed class Inventory
{
    readonly Dictionary<int, int> counts = new();

    /// <summary>True when the core says the game server's data stream stopped (a missed network segment): what we show is no longer live.</summary>
    public bool Stalled { get; private set; }

    /// <summary>False until the login snapshot arrived: before that we know nothing, not even zeros.</summary>
    public bool Ready { get; private set; }

    /// <summary>Level and ascension phase of the characters the account owns. Read at login only: stale after an in-session level-up.</summary>
    public Dictionary<int, (int Level, int Ascension)> Avatars { get; } = new();

    /// <summary>Every artifact the account owns, by guid. Read at login; new drops are added, upgrades replace the entry, consumed artifacts are removed and lock changes are applied.</summary>
    public Dictionary<long, RawArtifact> Artifacts { get; } = new();

    /// <summary>Raised for a new artifact that dropped during the session (not for the login list).</summary>
    public event Action<RawArtifact>? ArtifactDropped;

    /// <summary>Raised whenever the artifact list changed: the login list or a new drop.</summary>
    public event Action? ArtifactsChanged;

    /// <summary>Which character wears what: guid of an artifact (or weapon) -> avatar id. Read at login, updated when an artifact moves.</summary>
    public Dictionary<long, int> Equipped { get; } = new();

    public int Owned(int itemId) => counts.GetValueOrDefault(itemId);

    static RawArtifact ParseArtifact(JsonElement a)
    {
        static int[] Ints(JsonElement e) => e.EnumerateArray().Select(x => x.GetInt32()).ToArray();
        return new RawArtifact(a.GetProperty("guid").GetInt64(), a.GetProperty("id").GetInt32(), a.GetProperty("level").GetInt32(),
            a.GetProperty("main").GetInt32(), Ints(a.GetProperty("rolls")), Ints(a.GetProperty("hidden")), a.GetProperty("locked").GetBoolean());
    }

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
            case "artifacts":
                Artifacts.Clear();
                foreach (var a in r.GetProperty("artifacts").EnumerateArray())
                {
                    var raw = ParseArtifact(a);
                    Artifacts[raw.Guid] = raw;
                }
                ArtifactsChanged?.Invoke();
                break;
            case "artifact" when Ready:
                var drop = ParseArtifact(r);
                var known = Artifacts.ContainsKey(drop.Guid); // same packet for a drop and for an upgrade / lock change
                Artifacts[drop.Guid] = drop;
                if (!known) ArtifactDropped?.Invoke(drop);
                ArtifactsChanged?.Invoke();
                break;
            case "artifacts_removed" when Ready: // enhancement fodder; guids of other items are simply not found
                var removed = false;
                foreach (var g in r.GetProperty("guids").EnumerateArray()) removed |= Artifacts.Remove(g.GetInt64());
                if (removed) ArtifactsChanged?.Invoke();
                break;
            case "stalled": Stalled = true; break;
            case "recovered": Stalled = false; break;
            case "equip": // an artifact moved to another character (a swap sends one line per artifact)
                Equipped[r.GetProperty("guid").GetInt64()] = r.GetProperty("avatar").GetInt32();
                ArtifactsChanged?.Invoke();
                break;
            case "artifact_lock" when Ready:
                if (Artifacts.TryGetValue(r.GetProperty("guid").GetInt64(), out var current))
                {
                    Artifacts[current.Guid] = current with { Locked = r.GetProperty("locked").GetBoolean() };
                    ArtifactsChanged?.Invoke();
                }
                break;
            case "avatars":
                Avatars.Clear();
                Equipped.Clear();
                foreach (var a in r.GetProperty("avatars").EnumerateArray())
                {
                    var avatarId = a.GetProperty("id").GetInt32();
                    Avatars[avatarId] = (a.GetProperty("level").GetInt32(), a.GetProperty("ascension").GetInt32());
                    if (a.TryGetProperty("equip", out var equip)) // older cores do not send it
                        foreach (var guid in equip.EnumerateArray()) Equipped[guid.GetInt64()] = avatarId;
                }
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
