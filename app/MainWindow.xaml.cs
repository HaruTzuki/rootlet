using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using System.Runtime.InteropServices;

namespace Rootlet.App;

public record Row(string Name, string Text, bool Done, Brush RarityBrush, double Progress);
public record CharacterItem(int Id, string Name);

public partial class MainWindow : Window
{
    // Ascension phases are 0..6, talent levels 1..10. Needs everything after "from" up to "to".
    static readonly (string Kind, string Label, int Min, int Max)[] GoalDefs =
    [
        ("ascension", "Ascension phase", 0, 6),
        ("normal", "Normal attack", 1, 10),
        ("skill", "Skill", 1, 10),
        ("burst", "Burst", 1, 10),
    ];

    // Global hotkey (works while the game has focus), like GeForce's overlay shortcut. Change the constants to rebind.
    const int HotkeyId = 1, WmHotkey = 0x0312, ModNoRepeat = 0x4000;
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, int modifiers, int key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    // A window without the Windows frame maximises over the taskbar unless we say what size "maximised" is.
    const int WmGetMinMaxInfo = 0x0024, MonitorDefaultToNearest = 2;
    [StructLayout(LayoutKind.Sequential)] struct Pt { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct Rc { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MinMaxInfo { public Pt Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public Rc Monitor, Work; public int Flags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    /// <summary>Maximised = the monitor's work area (screen minus taskbar), on whichever monitor the window is on.</summary>
    void FitMaximizedToWorkArea(IntPtr hwnd, IntPtr lParam)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, MonitorDefaultToNearest), ref info)) return;
        var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        mmi.MaxPosition = new Pt { X = info.Work.Left - info.Monitor.Left, Y = info.Work.Top - info.Monitor.Top };
        mmi.MaxSize = new Pt { X = info.Work.Right - info.Work.Left, Y = info.Work.Bottom - info.Work.Top };
        var dpi = VisualTreeHelper.GetDpi(this);
        mmi.MinTrackSize = new Pt { X = (int)(MinWidth * dpi.DpiScaleX), Y = (int)(MinHeight * dpi.DpiScaleY) }; // we handle the message, so keep the minimum size
        Marshal.StructureToPtr(mmi, lParam, true);
    }

    // Item rarity (0..5) -> strip colour: grey, grey, green, blue, purple, gold.
    static readonly Brush[] RarityBrushes = new[] { "#8A8F9E", "#8A8F9E", "#6BB38A", "#5B8FD9", "#A87FD6", "#D9A441" }
        .Select(c => (Brush)new BrushConverter().ConvertFrom(c)!).ToArray();

    AppSettings settings = Settings.Load();
    HotkeySetting hotkey;
    string searchText = ""; // what the user typed in the character box; "" = show everybody
    bool filtering;          // true while we refresh the list, so our own text changes are ignored
    readonly Catalog catalog;
    readonly Inventory inventory = new();
    readonly List<(string Kind, ComboBox From, ComboBox To)> goalBoxes = [];
    List<Need> needs = [];
    bool suppress; // true while we set the combo boxes ourselves
    Process? core;
    OverlayWindow overlay = null!; // created in the constructor

    // The overlay is only shown while the game runs (process names without ".exe": global and China clients).
    static readonly string[] GameProcesses = ["GenshinImpact", "YuanShen"];
    bool gameRunning;
    bool overlayAlways; // dev flag: ignore the game check

    public MainWindow()
    {
        InitializeComponent();
        hotkey = settings.Hotkey;
        Status.Visibility = settings.ShowStatus ? Visibility.Visible : Visibility.Collapsed;
        var args = Environment.GetCommandLineArgs();
        string? Arg(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;

        // --db wins; else the downloaded copy, falling back to the bundled one if it is missing or unusable.
        var bundled = Path.Combine(AppContext.BaseDirectory, "rootlet.db");
        var dbPath = Arg("--db") ?? (File.Exists(DbUpdater.UserDb) ? DbUpdater.UserDb : bundled);
        try
        {
            try { catalog = new Catalog(dbPath); }
            catch when (dbPath == DbUpdater.UserDb) { dbPath = bundled; catalog = new Catalog(dbPath); }
        }
        catch (Exception e)
        {
            MessageBox.Show($"Cannot open {dbPath}\n\n{e.Message}", "Rootlet");
            Environment.Exit(1);
            return;
        }

        foreach (var (kind, label, min, max) in GoalDefs)
        {
            var from = Box(min, max);
            var to = Box(min, max);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
            row.Children.Add(new TextBlock { Text = label, Width = 130, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("Muted") });
            row.Children.Add(from);
            row.Children.Add(new TextBlock { Text = "   →   ", VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("Gold") });
            row.Children.Add(to);
            GoalsPanel.Children.Add(row);
            goalBoxes.Add((kind, from, to));
        }

        var characters = catalog.Characters().Select(c => new CharacterItem(c.Id, c.Name)).ToList();
        CharacterBox.ItemsSource = characters;
        CollectionViewSource.GetDefaultView(characters).Filter =
            o => searchText == "" || ((CharacterItem)o).Name.Contains(searchText, StringComparison.OrdinalIgnoreCase);
        CharacterBox.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => OnSearchTyped()));
        CharacterBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) PickFirstMatch(); };
        CharacterBox.LostKeyboardFocus += (_, e) =>
        {
            var clickedAnItem = e.NewFocus is DependencyObject d && ItemsControl.ItemsControlFromItemContainer(d) == CharacterBox;
            if (searchText != "" && !clickedAnItem) PickFirstMatch();
        };
        ShowOverlay.Content = $"Show overlay ({hotkey})";
        SettingsButton.Click += (_, _) => OpenSettings();
        AboutButton.Click += (_, _) => new AboutWindow { Owner = this }.ShowDialog();
        NavLevelUp.Checked += (_, _) => ShowPage(artifacts: false);
        NavArtifacts.Checked += (_, _) => ShowPage(artifacts: true);
        CharacterBox.SelectionChanged += (_, _) => { UseOwnedAscension(); Recalculate(); };
        // One overlay window for the whole session, only shown/hidden: it keeps the position you dragged it to.
        overlay = new OverlayWindow();
        ShowOverlay.Checked += (_, _) => UpdateOverlayVisibility();
        ShowOverlay.Unchecked += (_, _) => { MoveOverlay.IsChecked = false; UpdateOverlayVisibility(); };
        MoveOverlay.Checked += (_, _) => { overlay.SetMovable(true); UpdateOverlayVisibility(); };
        MoveOverlay.Unchecked += (_, _) => { overlay.SetMovable(false); UpdateOverlayVisibility(); };
        gameRunning = IsGameRunning();
        var gameTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        gameTimer.Tick += (_, _) =>
        {
            var running = IsGameRunning();
            if (running == gameRunning) return;
            gameRunning = running;
            UpdateOverlayVisibility();
        };
        gameTimer.Start();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(hwnd).AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg == WmGetMinMaxInfo) { FitMaximizedToWorkArea(h, l); handled = true; }
                if (msg == WmHotkey && w.ToInt32() == HotkeyId) { ShowOverlay.IsChecked = ShowOverlay.IsChecked != true; handled = true; }
                return IntPtr.Zero;
            });
            if (!RegisterHotKey(hwnd, HotkeyId, hotkey.Modifiers | ModNoRepeat, hotkey.Key))
                SetStatus($"Hotkey {hotkey} is already used by another program; change it in Settings or use the checkbox.");
        };
        Closed += (_, _) => { SaveState(); UnregisterHotKey(new WindowInteropHelper(this).Handle, HotkeyId); overlay?.Close(); toast?.Close(); try { core?.Kill(true); } catch { /* already gone */ } catalog.Dispose(); };

        inventory.ArtifactDropped += OnArtifactDrop;
        devRun = Arg("--feed") != null;
        RestoreState(characters);
        SetStatus("Waiting for the game login (start the core before the game, then log in).");
        // Dev helpers (used to take screenshots): preselect a character / open the overlay.
        if (Arg("--pick") is { } pick) CharacterBox.SelectedItem = characters.FirstOrDefault(c => c.Name == pick.Replace('_', ' '));
        if (args.Contains("--maximize")) Loaded += (_, _) => WindowState = WindowState.Maximized;
        overlayAlways = args.Contains("--overlay");
        if (overlayAlways || args.Contains("--overlay-checked")) ShowOverlay.IsChecked = true;
        UpdateOverlayVisibility();
        if (args.Contains("--settings")) Loaded += (_, _) => OpenSettings();
        if (args.Contains("--artifacts")) Loaded += (_, _) => NavArtifacts.IsChecked = true;
        if (args.Contains("--about")) Loaded += (_, _) => new AboutWindow { Owner = this }.ShowDialog();
        var feed = Arg("--feed");
        if (feed != null) _ = ReplayFile(feed);
        else StartCore(Arg("--core") ?? Path.Combine(AppContext.BaseDirectory, "rootlet-core.exe"));
    }

    static bool IsGameRunning() => GameProcesses.Any(name =>
    {
        var found = Process.GetProcessesByName(name);
        foreach (var p in found) p.Dispose();
        return found.Length > 0;
    });

    /// <summary>The box means "I want the overlay"; it is only visible while the game runs
    /// (or while you drag it into place with "Move overlay").</summary>
    void UpdateOverlayVisibility()
    {
        var show = ShowOverlay.IsChecked == true && (gameRunning || overlayAlways || MoveOverlay.IsChecked == true);
        if (show && !overlay.IsVisible) { overlay.Show(); Render(); }
        else if (!show && overlay.IsVisible) overlay.Hide();
        GameState.Text = gameRunning ? "Game detected." : "Game not running: the overlay appears once it starts.";
    }

    ComboBox Box(int min, int max)
    {
        var box = new ComboBox { Width = 60, ItemsSource = Enumerable.Range(min, max - min + 1).ToList(), SelectedIndex = 0 };
        box.SelectionChanged += (_, _) => { if (!suppress) Recalculate(); };
        return box;
    }

    /// <summary>For a character the account owns: ascension goal = from its current phase up to 6. Talents stay manual.</summary>
    void UseOwnedAscension()
    {
        if (CharacterBox.SelectedItem is not CharacterItem c || !inventory.Avatars.TryGetValue(c.Id, out var a)) return;
        var asc = goalBoxes.First(g => g.Kind == "ascension");
        suppress = true;
        asc.From.SelectedItem = a.Ascension;
        asc.To.SelectedItem = 6;
        suppress = false;
    }

    /// <summary>Typing in the combo filters its list; picking an item (text == its name) shows the full list again.</summary>
    void OnSearchTyped()
    {
        if (filtering) return;
        var text = CharacterBox.Text ?? "";
        searchText = CharacterBox.SelectedItem is CharacterItem sel && sel.Name == text ? "" : text.Trim();
        filtering = true;
        var box = CharacterBox.Template.FindName("PART_EditableTextBox", CharacterBox) as TextBox;
        var caret = box?.CaretIndex ?? 0;
        CollectionViewSource.GetDefaultView(CharacterBox.ItemsSource).Refresh(); // may reset the text: put it back
        CharacterBox.Text = text;
        if (box != null) box.CaretIndex = Math.Min(caret, text.Length);
        filtering = false;
        if (searchText != "") CharacterBox.IsDropDownOpen = true;
    }

    /// <summary>Enter or leaving the box: take the first match of what was typed; no match puts the old name back.</summary>
    void PickFirstMatch()
    {
        var first = CharacterBox.Items.Cast<CharacterItem>().FirstOrDefault();
        searchText = "";
        filtering = true;
        CollectionViewSource.GetDefaultView(CharacterBox.ItemsSource).Refresh();
        filtering = false;
        CharacterBox.IsDropDownOpen = false;
        if (first != null) CharacterBox.SelectedItem = first;
        CharacterBox.Text = (CharacterBox.SelectedItem as CharacterItem)?.Name ?? "";
    }

    // Not saved in --feed (dev/screenshot) runs, so tests never overwrite the real settings.
    bool devRun;

    void RestoreState(List<CharacterItem> characters)
    {
        if (characters.FirstOrDefault(c => c.Id == settings.Character) is { } c) CharacterBox.SelectedItem = c;
        if (settings.Goals is { } g && g.Length == goalBoxes.Count * 2)
        {
            suppress = true;
            for (var i = 0; i < goalBoxes.Count; i++)
            {
                goalBoxes[i].From.SelectedItem = g[i * 2];
                goalBoxes[i].To.SelectedItem = g[i * 2 + 1];
            }
            suppress = false;
            Recalculate();
        }
        // shortcut: no check that the saved position is on a connected monitor; clamp to the virtual screen.
        if (settings.OverlayLeft is { } l && settings.OverlayTop is { } t)
        {
            overlay.Left = Math.Clamp(l, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100);
            overlay.Top = Math.Clamp(t, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 50);
        }
        if (settings.OverlayOn) ShowOverlay.IsChecked = true;
    }

    void SaveState()
    {
        if (devRun) return;
        settings = settings with
        {
            Character = (CharacterBox.SelectedItem as CharacterItem)?.Id,
            Goals = goalBoxes.SelectMany(g => new[] { g.From.SelectedItem as int? ?? 0, g.To.SelectedItem as int? ?? 0 }).ToArray(),
            OverlayOn = ShowOverlay.IsChecked == true,
            OverlayLeft = overlay.Left,
            OverlayTop = overlay.Top,
        };
        Settings.Save(settings);
    }

    void OpenSettings()
    {
        var dialog = new SettingsWindow(settings) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        var next = settings with { ShowStatus = dialog.ShowStatusMessages };
        if (dialog.Hotkey != hotkey)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            UnregisterHotKey(hwnd, HotkeyId);
            if (RegisterHotKey(hwnd, HotkeyId, dialog.Hotkey.Modifiers | ModNoRepeat, dialog.Hotkey.Key))
            {
                hotkey = dialog.Hotkey;
                next = next with { Modifiers = hotkey.Modifiers, Key = hotkey.Key };
                ShowOverlay.Content = $"Show overlay ({hotkey})";
                SetStatus($"Overlay shortcut is now {hotkey}.");
            }
            else
            {
                RegisterHotKey(hwnd, HotkeyId, hotkey.Modifiers | ModNoRepeat, hotkey.Key); // keep the old one working
                MessageBox.Show($"{dialog.Hotkey} is already used by another program. Kept {hotkey}.", "Rootlet");
            }
        }
        settings = next;
        Settings.Save(settings);
        Status.Visibility = settings.ShowStatus ? Visibility.Visible : Visibility.Collapsed;
    }

    ArtifactData? artifactData;
    ArtifactsPage? artifactsPage;
    ToastWindow? toast;

    /// <summary>A new artifact dropped: if it fits a rule, show the pop-up (also when the artifacts window is closed).</summary>
    void OnArtifactDrop(RawArtifact raw)
    {
        if (!settings.ArtifactToasts || settings.Rules is not { Length: > 0 } rules) return;
        artifactData ??= catalog.Artifacts();
        if (artifactData.Resolve(raw) is not { } artifact || ArtifactData.BestMatch(rules, artifact) is not { } best) return;
        ShowToast(ArtifactsPage.ToastRow(artifact, best.Rule, best.Result));
    }

    void ShowToast(MatchRow row) => (toast ??= new ToastWindow()).Add(row);

    /// <summary>Sidebar: shows the Level Up page or the Artifacts page. The Artifacts page is built the first time it is opened.</summary>
    void ShowPage(bool artifacts)
    {
        if (artifacts) ArtifactsHost.Content ??= CreateArtifactsPage();
        LevelUpPage.Visibility = artifacts ? Visibility.Collapsed : Visibility.Visible;
        ArtifactsHost.Visibility = artifacts ? Visibility.Visible : Visibility.Collapsed;
    }

    ArtifactsPage CreateArtifactsPage()
    {
        artifactData ??= catalog.Artifacts();
        var rules = settings.Rules?.ToList() ?? [];
        // Dev runs start empty and are never saved: seed one example so the screen is not blank.
        if (devRun && rules.Count == 0)
        {
            rules.Add(new ArtifactRule("Crit circlet", null, "circlet", "CRITICAL", ["CRITICAL_HURT", "CHARGE_EFFICIENCY", "ATTACK_PERCENT"], 2));
            SaveRules(rules); // so the pop-up test sees it (not written to disk in dev runs)
        }
        artifactsPage = new ArtifactsPage(artifactData, inventory, rules, SaveRules, settings.ArtifactToasts, SaveToasts, ShowToast, ExportGood);
        inventory.ArtifactsChanged += () => artifactsPage.Refresh();
        return artifactsPage;
    }

    /// <summary>Saves every artifact we know as a GOOD file (what Genshin Optimizer imports). Artifacts only.</summary>
    void ExportGood()
    {
        var owner = (Window)this;
        if (!inventory.Ready || inventory.Artifacts.Count == 0)
        {
            MessageBox.Show(owner, "No artifacts yet: Rootlet reads your inventory when you log in to the game. Start the core, then log in.", "Rootlet");
            return;
        }
        artifactData ??= catalog.Artifacts();
        var names = catalog.Characters().ToDictionary(c => c.Id, c => c.Name);
        string WornBy(long guid) => inventory.Equipped.TryGetValue(guid, out var id) ? GoodExport.CharacterKey(id, names.GetValueOrDefault(id)) : "";
        var artifacts = inventory.Artifacts.Values.Select(artifactData.Resolve).OfType<Artifact>().ToList();
        var result = GoodExport.Build(artifacts, WornBy);
        if (artifacts.Count < inventory.Artifacts.Count)
            result.Skipped.Add($"{inventory.Artifacts.Count - artifacts.Count} not recognised (the game is newer than rootlet.db)");

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export artifacts for Genshin Optimizer", Filter = "GOOD file (*.json)|*.json", DefaultExt = ".json",
            FileName = $"rootlet-artifacts-{DateTime.Now:yyyy-MM-dd-HHmm}.json",
        };
        if (dialog.ShowDialog(owner) != true) return;
        File.WriteAllText(dialog.FileName, result.Json, new System.Text.UTF8Encoding(false));
        var text = $"Exported {result.Exported} artifacts to\n{dialog.FileName}\n\nImport it in Genshin Optimizer (its database page). It contains artifacts only.";
        if (result.Skipped.Count > 0) text += "\n\nLeft out:\n• " + string.Join("\n• ", result.Skipped);
        text += "\n\nThe list follows drops, upgrades, consumed artifacts, lock changes and re-equipping since your login, as long as Rootlet was running the whole time.";
        MessageBox.Show(owner, text, "Rootlet");
    }

    void SaveToasts(bool on)
    {
        settings = settings with { ArtifactToasts = on };
        if (!devRun) Settings.Save(settings);
    }

    void SaveRules(List<ArtifactRule> rules)
    {
        settings = settings with { Rules = rules.ToArray() };
        if (!devRun) Settings.Save(settings);
    }

    void Recalculate()
    {
        if (CharacterBox.SelectedItem is not CharacterItem c) { needs = []; Render(); return; }
        var goals = goalBoxes.Where(g => g.From.SelectedItem != null && g.To.SelectedItem != null)
            .Select(g => new Goal(g.Kind, (int)g.From.SelectedItem, (int)g.To.SelectedItem));
        needs = catalog.Needs(c.Id, goals);
        Render();
    }

    void Render()
    {
        var rows = needs.Select(n =>
        {
            var owned = inventory.Owned(n.ItemId);
            return new Row(n.Name, inventory.Ready ? $"{owned}/{n.Count}" : $"?/{n.Count}", inventory.Ready && owned >= n.Count,
                RarityBrushes[Math.Clamp(n.Rarity, 0, 5)], inventory.Ready ? Math.Min(1.0, (double)owned / n.Count) : 0);
        }).ToList();
        Materials.ItemsSource = rows;
        overlay.Rows = rows;
        var info = CharacterInfoText();
        CharacterInfo.Text = info;
        var asc = CharacterBox.SelectedItem is CharacterItem ch && inventory.Avatars.TryGetValue(ch.Id, out var av) ? av.Ascension : -1;
        Pips.Text = asc < 0 ? "" : new string('◆', asc) + new string('◇', 6 - asc); // ascension phase, like the in-game stars
        overlay.Header = CharacterBox.SelectedItem is CharacterItem c ? (info == "" ? c.Name : $"{c.Name}  {info}") : "";
    }

    /// <summary>"Lv 80 (Asc 5)" for an owned character; empty until we know the account.</summary>
    string CharacterInfoText()
    {
        if (CharacterBox.SelectedItem is not CharacterItem c || inventory.Avatars.Count == 0) return "";
        return inventory.Avatars.TryGetValue(c.Id, out var a) ? $"Lv {a.Level} (Asc {a.Ascension})" : "Not owned";
    }

    void OnLine(string line)
    {
        try
        {
            var wasReady = inventory.Ready;
            var wasStalled = inventory.Stalled;
            var hadAvatars = inventory.Avatars.Count > 0;
            var changedAvatar = inventory.Apply(line);
            if (changedAvatar != null && CharacterBox.SelectedItem is CharacterItem sel && sel.Id == changedAvatar)
            {
                UseOwnedAscension(); // just ascended: the remaining goal starts from the new phase
                Recalculate();
            }
            if (!hadAvatars && inventory.Avatars.Count > 0) { UseOwnedAscension(); Recalculate(); } // character was picked before login
            if (!wasReady && inventory.Ready) SetStatus("Connected: live inventory.");
            if (!wasStalled && inventory.Stalled) SetStatus("Lost the game's data stream: numbers may be out of date. Log out and back in (or restart the game after starting Rootlet).");
            if (wasStalled && !inventory.Stalled) SetStatus("Live again.");
            Render();
        }
        catch (Exception e) { SetStatus($"Bad line from core: {e.Message}"); }
    }

    void SetStatus(string text) => Status.Text = text;

    void StartCore(string path)
    {
        if (!File.Exists(path)) { SetStatus($"Core not found: {path}"); return; }
        core = Process.Start(new ProcessStartInfo(path)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        core.OutputDataReceived += (_, e) => { if (e.Data != null) Dispatcher.Invoke(() => OnLine(e.Data)); };
        core.ErrorDataReceived += (_, e) => { if (e.Data != null) Dispatcher.Invoke(() => SetStatus($"core: {e.Data}")); };
        core.EnableRaisingEvents = true;
        core.Exited += (_, _) => Dispatcher.Invoke(() => SetStatus($"Core stopped (exit code {core.ExitCode}). Restart the app."));
        core.BeginOutputReadLine();
        core.BeginErrorReadLine();
    }

    /// <summary>Dev mode: replay a recorded JSON-lines file instead of starting the core.</summary>
    async Task ReplayFile(string path)
    {
        foreach (var line in File.ReadLines(path))
        {
            await Task.Delay(400);
            OnLine(line);
        }
    }
}
