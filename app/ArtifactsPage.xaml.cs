using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Rootlet.App;

public record Option<T>(T Value, string Label)
{
    public override string ToString() => Label; // also what screen readers and UI tests see
}
public record RuleLine(string Name, string Summary)
{
    public override string ToString() => $"{Name}: {Summary}";
}
public record MatchRow(string Title, string Detail, string Badge, Brush Strip, bool Yes);

/// <summary>The Artifacts page: rule editor (left) and the owned artifacts that match the selected rule (right). Every edit is saved at once.</summary>
public partial class ArtifactsPage : UserControl
{
    const int MaxRows = 300; // a loose rule can match thousands: show the best ones
    static readonly Brush YesBrush = Frozen("#9CCB7E"), MaybeBrush = Frozen("#D3A441");
    static Brush Frozen(string color) { var b = (Brush)new BrushConverter().ConvertFrom(color)!; b.Freeze(); return b; }

    readonly ArtifactData data;
    readonly Inventory inventory;
    readonly List<ArtifactRule> rules;
    readonly Action<List<ArtifactRule>> save;
    readonly Action<MatchRow> showToast;
    readonly ObservableCollection<RuleLine> lines = [];
    int sel = -1;
    bool suppress; // true while we fill the controls ourselves

    public ArtifactsPage(ArtifactData data, Inventory inventory, List<ArtifactRule> rules, Action<List<ArtifactRule>> save,
        bool toasts, Action<bool> saveToasts, Action<MatchRow> showToast, Action export)
    {
        InitializeComponent();
        this.data = data; this.inventory = inventory; this.rules = rules; this.save = save; this.showToast = showToast;
        ToastBox.IsChecked = toasts;
        ToastBox.Click += (_, _) => saveToasts(ToastBox.IsChecked == true);
        TestButton.Click += (_, _) => TestToast();
        ExportButton.Click += (_, _) => export();

        SetBox.ItemsSource = new[] { new Option<int?>(null, "Any set") }
            .Concat(data.Sets.OrderBy(s => s.Value).Select(s => new Option<int?>(s.Key, s.Value))).ToList();
        SlotBox.ItemsSource = new[] { new Option<string?>(null, "Any slot") }
            .Concat(ArtifactData.Slots.Select(s => new Option<string?>(s, Stats.SlotLabel(s)))).ToList();
        MinBox.ItemsSource = Enumerable.Range(0, 5).ToList();
        RarityBox.ItemsSource = Enumerable.Range(1, 5).ToList();
        RuleList.ItemsSource = lines;
        foreach (var r in rules) lines.Add(Line(r));

        RuleList.SelectionChanged += (_, _) => { if (!suppress) { sel = RuleList.SelectedIndex; Load(); } };
        NewButton.Click += (_, _) => NewRule();
        DeleteButton.Click += (_, _) => DeleteRule();
        NameBox.TextChanged += (_, _) => OnEdited();
        SetBox.SelectionChanged += (_, _) => OnEdited();
        MinBox.SelectionChanged += (_, _) => OnEdited();
        RarityBox.SelectionChanged += (_, _) => OnEdited();
        SlotBox.SelectionChanged += (_, _) => { if (!suppress) { RebuildMainAndSubs(); OnEdited(); } };
        MainBox.SelectionChanged += (_, _) => { if (!suppress) { RebuildMainAndSubs(); OnEdited(); } };

        if (rules.Count > 0) RuleList.SelectedIndex = 0; else Load();
    }

    string? SlotValue => (SlotBox.SelectedItem as Option<string?>)?.Value;
    string? MainValue => (MainBox.SelectedItem as Option<string?>)?.Value;
    List<string> TickedSubs => SubsPanel.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();

    string Summary(ArtifactRule r)
    {
        var parts = new List<string>
        {
            r.SetId is { } id ? data.Sets.GetValueOrDefault(id, "?") : "Any set",
            r.Slot is { } s ? Stats.SlotLabel(s) : "Any slot",
            r.Main is { } m ? Stats.Display(m) : "Any main stat",
        };
        if (r.Subs.Count > 0) parts.Add($"≥{r.MinSubs} of " + string.Join(", ", r.Subs.Select(Stats.Display)));
        return string.Join(" · ", parts);
    }

    RuleLine Line(ArtifactRule r) => new(r.Name == "" ? "(no name)" : r.Name, Summary(r));

    void NewRule()
    {
        rules.Add(new ArtifactRule("New rule", null, null, null, [], 0));
        lines.Add(Line(rules[^1]));
        RuleList.SelectedIndex = rules.Count - 1;
        save(rules);
        NameBox.Focus();
        NameBox.SelectAll();
    }

    void DeleteRule()
    {
        if (sel < 0) return;
        var at = sel;
        rules.RemoveAt(at);
        lines.RemoveAt(at); // the list moves its own selection; the SelectionChanged handler reloads the editor
        if (rules.Count > 0) RuleList.SelectedIndex = Math.Min(at, rules.Count - 1);
        else { sel = -1; Load(); }
        save(rules);
    }

    /// <summary>Fills the editor from the selected rule (or disables it when there is none).</summary>
    void Load()
    {
        EditorCard.IsEnabled = sel >= 0;
        DeleteButton.IsEnabled = sel >= 0;
        suppress = true;
        var rule = sel >= 0 ? rules[sel] : new ArtifactRule("", null, null, null, [], 0);
        NameBox.Text = rule.Name;
        SetBox.SelectedItem = SetBox.Items.Cast<Option<int?>>().First(o => o.Value == rule.SetId);
        SlotBox.SelectedItem = SlotBox.Items.Cast<Option<string?>>().First(o => o.Value == rule.Slot);
        FillMains(rule.Slot, rule.Main);
        BuildSubs(rule.Main, rule.Subs);
        MinBox.SelectedItem = rule.MinSubs;
        RarityBox.SelectedItem = rule.MinRarity;
        suppress = false;
        ShowProblems(sel >= 0 ? rule : null);
        RefreshMatches();
    }

    /// <summary>Main stat choices for a slot (every slot when "any"), keeping the current one if it still fits.</summary>
    void FillMains(string? slot, string? current)
    {
        var allowed = slot != null ? ArtifactData.AllowedMains(slot) : ArtifactData.Slots.SelectMany(ArtifactData.AllowedMains).Distinct().ToList();
        var options = new[] { new Option<string?>(null, "Any main stat") }.Concat(allowed.Select(a => new Option<string?>(a, Stats.Display(a)))).ToList();
        MainBox.ItemsSource = options;
        MainBox.SelectedItem = options.FirstOrDefault(o => o.Value == current) ?? options[0];
    }

    /// <summary>One checkbox per substat the artifact can have; the main stat itself is never offered.</summary>
    void BuildSubs(string? main, IEnumerable<string> ticked)
    {
        var on = ticked.ToHashSet();
        SubsPanel.Children.Clear();
        foreach (var stat in data.AllowedSubs(main))
        {
            var box = new CheckBox { Content = Stats.Display(stat), Tag = stat, IsChecked = on.Contains(stat), Width = 160, Margin = new Thickness(0, 0, 0, 6) };
            box.Click += (_, _) => OnEdited();
            SubsPanel.Children.Add(box);
        }
    }

    /// <summary>The slot or main stat changed: refresh what depends on them, keeping every choice that is still possible.</summary>
    void RebuildMainAndSubs()
    {
        suppress = true;
        FillMains(SlotValue, MainValue);
        BuildSubs(MainValue, TickedSubs);
        suppress = false;
    }

    void OnEdited()
    {
        if (suppress || sel < 0) return;
        var old = rules[sel];
        var subs = TickedSubs;
        var changed = !subs.SequenceEqual(old.Subs);
        // Ticking substats keeps "all of them" as the default; otherwise the number stays unless it can no longer be reached.
        var min = changed ? (old.MinSubs == old.Subs.Count ? subs.Count : Math.Min(old.MinSubs, subs.Count)) : (MinBox.SelectedItem as int? ?? 0);
        min = Math.Min(min, 4);
        var rule = new ArtifactRule(NameBox.Text, (SetBox.SelectedItem as Option<int?>)?.Value, SlotValue, MainValue, subs, min,
            RarityBox.SelectedItem as int? ?? 5);
        rules[sel] = rule;
        suppress = true;
        MinBox.SelectedItem = min;
        lines[sel] = Line(rule); // replacing the line drops the list's selection: put it back
        RuleList.SelectedIndex = sel;
        suppress = false;
        save(rules);
        ShowProblems(rule);
        RefreshMatches();
    }

    void ShowProblems(ArtifactRule? rule)
    {
        var problems = rule == null ? [] : data.Problems(rule);
        ProblemsText.Text = string.Join("\n", problems);
        ProblemsText.Visibility = problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Called by the main window when the artifact list changed (login list or a new drop).</summary>
    public void Refresh() => RefreshMatches();

    void RefreshMatches()
    {
        if (sel < 0) { Matches.ItemsSource = null; MatchSummary.Text = "Create a rule with “New rule”."; return; }
        if (!inventory.Ready) { Matches.ItemsSource = null; MatchSummary.Text = "Waiting for the game login: your artifacts load then."; return; }
        var rule = rules[sel];
        if (rule.SetId == null && rule.Slot == null && rule.Main == null && rule.Subs.Count == 0)
        {
            Matches.ItemsSource = null; // "everything" is not a useful answer
            MatchSummary.Text = "Pick at least a set, slot, main stat or substat to see matches.";
            return;
        }
        var wanted = rule.Subs.Distinct().ToList();
        var found = new List<(Artifact A, MatchResult M)>();
        var unknown = 0;
        foreach (var raw in inventory.Artifacts.Values)
        {
            if (data.Resolve(raw) is not { } a) { unknown++; continue; }
            var m = ArtifactData.Match(rule, a);
            if (m.Verdict != Verdict.No) found.Add((a, m));
        }
        found = found.OrderByDescending(f => f.M.Verdict).ThenByDescending(f => f.M.Count).ThenByDescending(f => f.A.Level).ToList();
        var yes = found.Count(f => f.M.Verdict == Verdict.Yes);
        Matches.ItemsSource = found.Take(MaxRows).Select(f => ToRow(f.A, f.M, rule, wanted)).ToList();
        MatchSummary.Text = $"{inventory.Artifacts.Count} artifacts owned: {yes} match, {found.Count - yes} maybe (the hidden substat would complete them)."
            + (found.Count > MaxRows ? $" Showing the first {MaxRows}." : "")
            + (unknown > 0 ? $" {unknown} not recognised (the game is newer than rootlet.db)." : "");
    }

    /// <summary>"Test pop-up": shows the pop-up for the best artifact of the selected rule (or a sample line if nothing matches yet),
    /// so you can see where it appears.</summary>
    void TestToast()
    {
        if (sel < 0) return;
        var rule = rules[sel];
        var best = inventory.Artifacts.Values.Select(data.Resolve).OfType<Artifact>()
            .Select(a => (A: a, M: ArtifactData.Match(rule, a))).Where(x => x.M.Verdict != Verdict.No)
            .OrderByDescending(x => x.M.Verdict).ThenByDescending(x => x.M.Count).Cast<(Artifact A, MatchResult M)?>().FirstOrDefault();
        showToast(best is { } b ? ToastRow(b.A, rule, b.M)
            : new MatchRow($"◆ {rule.Name}", "This is how a matching drop will look.", "test", YesBrush, true));
    }

    /// <summary>The pop-up line: the rule's name on top, then the same artifact description as the list.</summary>
    public static MatchRow ToastRow(Artifact a, ArtifactRule rule, MatchResult m)
    {
        var row = ToRow(a, m, rule, rule.Subs.Distinct().ToList());
        return row with { Title = $"◆ {rule.Name}", Detail = $"{row.Title}\n{row.Detail}" };
    }

    static MatchRow ToRow(Artifact a, MatchResult m, ArtifactRule rule, List<string> wanted)
    {
        string Mark(string stat) => wanted.Contains(stat) && stat != a.Main ? "✔ " : "";
        var subs = string.Join(",  ", a.Subs.Select(s => $"{Mark(s.Stat)}{Stats.Display(s.Stat)} {Stats.Format(s.Stat, s.Value)}"));
        var hidden = a.Hidden.Count > 0 ? $"   (hidden: {string.Join(", ", a.Hidden.Select(h => Mark(h.Stat) + Stats.Display(h.Stat)))})" : "";
        var total = wanted.Count(s => s != a.Main);
        var yes = m.Verdict == Verdict.Yes;
        return new MatchRow($"{a.SetName} · {Stats.SlotLabel(a.Slot)} +{a.Level}  ·  {Stats.Display(a.Main)}", subs + hidden,
            yes ? $"{m.Count}/{total}" : $"{m.Count}/{total} +hidden", yes ? YesBrush : MaybeBrush, yes);
    }
}
