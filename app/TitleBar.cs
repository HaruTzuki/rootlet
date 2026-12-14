using System.Windows;
using System.Windows.Controls;

namespace Rootlet.App;

/// <summary>Our own window title bar (replaces the Windows one): title on the left, optional extra content
/// (e.g. a button) and the minimise / maximise / close buttons on the right. Look is in Theme.xaml.</summary>
public class TitleBar : ContentControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(TitleBar), new PropertyMetadata(""));
    public static readonly DependencyProperty ShowMinMaxProperty =
        DependencyProperty.Register(nameof(ShowMinMax), typeof(bool), typeof(TitleBar), new PropertyMetadata(true));

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public bool ShowMinMax { get => (bool)GetValue(ShowMinMaxProperty); set => SetValue(ShowMinMaxProperty, value); }

    static TitleBar() => DefaultStyleKeyProperty.OverrideMetadata(typeof(TitleBar), new FrameworkPropertyMetadata(typeof(TitleBar)));

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        var close = (Button)GetTemplateChild("PART_Close");
        var min = (Button)GetTemplateChild("PART_Min");
        var max = (Button)GetTemplateChild("PART_Max");
        close.Click += (_, _) => Window.GetWindow(this)?.Close();
        min.Click += (_, _) => { if (Window.GetWindow(this) is { } w) w.WindowState = WindowState.Minimized; };
        max.Click += (_, _) =>
        {
            if (Window.GetWindow(this) is { } w) w.WindowState = w.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        };
        Loaded += (_, _) =>
        {
            if (Window.GetWindow(this) is not { } w) return;
            void Sync() => max.Content = w.WindowState == WindowState.Maximized ? "" : ""; // restore / maximise glyph
            w.StateChanged += (_, _) => Sync();
            Sync();
        };
    }
}
