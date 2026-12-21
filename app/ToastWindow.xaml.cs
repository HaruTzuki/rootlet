using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Rootlet.App;

/// <summary>Small pop-up at the top centre of the screen. Drops that arrive together stack up (newest at the bottom);
/// it fades out a few seconds after the last one.</summary>
public partial class ToastWindow : Window
{
    const int MaxRows = 4;
    static readonly TimeSpan Visible = TimeSpan.FromSeconds(8);

    readonly ObservableCollection<MatchRow> rows = [];
    readonly DispatcherTimer timer = new() { Interval = Visible };

    public ToastWindow()
    {
        InitializeComponent();
        List.ItemsSource = rows;
        SourceInitialized += (_, _) => WindowStyles.Apply(this, clickThrough: true);
        SizeChanged += (_, _) => Place();
        timer.Tick += (_, _) => { timer.Stop(); FadeOut(); };
    }

    public void Add(MatchRow row)
    {
        rows.Add(row);
        while (rows.Count > MaxRows) rows.RemoveAt(0);
        BeginAnimation(OpacityProperty, null); // cancel a fade-out in progress
        if (!IsVisible)
        {
            Opacity = 0;
            Show();
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
        }
        else Opacity = 1;
        Place();
        timer.Stop();
        timer.Start();
    }

    void FadeOut()
    {
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(400));
        fade.Completed += (_, _) =>
        {
            if (timer.IsEnabled) return; // a new row arrived during the fade
            Hide();
            rows.Clear();
        };
        BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Top centre of the main screen, just below its top edge.</summary>
    void Place()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - ActualWidth) / 2;
        Top = area.Top + 24;
    }
}
