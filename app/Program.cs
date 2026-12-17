using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using Velopack;
using Velopack.Sources;

namespace Rootlet.App;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build().Run(); // must be first: handles install/update/uninstall hooks, then returns
        var dev = args.Contains("--feed") || args.Contains("--db"); // dev/screenshot runs need no admin and skip updates
#if !DEBUG
        if (!dev && !IsAdmin()) { Relaunch(args); return; }
#endif
        var app = new App();
        app.InitializeComponent();
        if (!dev)
        {
            DbUpdater.Refresh(); // before the window opens, so this start already uses the newest db
            _ = CheckForUpdate();
        }
        app.Run();
    }

    // The exe is asInvoker (Velopack starts it with CreateProcess, which fails on requireAdministrator), but the core
    // needs admin to capture packets, and it inherits ours. So ask for UAC by relaunching ourselves.
    static bool IsAdmin() => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    static void Relaunch(string[] args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args.Select(a => $"\"{a}\"")) { UseShellExecute = true, Verb = "runas" });
        }
        catch (Win32Exception) { } // UAC declined: just exit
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
