using Velopack;
using Velopack.Sources;

namespace Rootlet.App;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build().Run(); // must be first: handles install/update/uninstall hooks, then returns
        var app = new App();
        app.InitializeComponent();
        if (!args.Contains("--feed") && !args.Contains("--db")) // dev/screenshot runs skip updates
        {
            DbUpdater.Refresh(); // before the window opens, so this start already uses the newest db
            _ = CheckForUpdate();
        }
        app.Run();
    }

    // Downloads a newer GitHub release in the background and applies it when the app is closed
    // (never restarts mid-game). Does nothing when not installed by Velopack (dev, plain zip).
    static async Task CheckForUpdate()
    {
        try
        {
            var mgr = new UpdateManager(new GithubSource("https://github.com/HaruTzuki/rootlet", null, false));
            if (!mgr.IsInstalled) return;
            var update = await mgr.CheckForUpdatesAsync();
            if (update == null) return;
            await mgr.DownloadUpdatesAsync(update);
            mgr.WaitExitThenApplyUpdates(update, silent: true, restart: false);
        }
        catch { /* offline or rate-limited: try again next start */ }
    }
}
