using System.IO;
using System.Net.Http;
using Microsoft.Data.Sqlite;

namespace Rootlet.App;

/// <summary>Keeps a fresh rootlet.db in %APPDATA%\Rootlet (the bundled copy next to the exe is the offline fallback).</summary>
public static class DbUpdater
{
    const string Url = "https://github.com/HaruTzuki/rootlet/releases/latest/download/rootlet.db";
    public static readonly string UserDb = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rootlet", "rootlet.db");

    /// <summary>Downloads the latest db at start (max 5 s, so a bad network never blocks the app). Swaps it in only if it opens
    /// and has the schema this app understands; any failure keeps the current file.</summary>
    public static void Refresh()
    {
        var tmp = UserDb + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(UserDb)!);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            File.WriteAllBytes(tmp, http.GetByteArrayAsync(Url).GetAwaiter().GetResult());
            using (new Catalog(tmp)) { } // throws on a wrong/newer schema
            SqliteConnection.ClearAllPools(); // release the file before moving it
            File.Move(tmp, UserDb, overwrite: true);
        }
        catch { try { File.Delete(tmp); } catch { } }
    }
}
