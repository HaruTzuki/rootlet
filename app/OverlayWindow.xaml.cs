using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace Rootlet.App;

/// <summary>Transparent, always-on-top window the mouse passes through (no injection into the game).
/// Only visible over the game in windowed/borderless mode, not exclusive fullscreen.</summary>
public partial class OverlayWindow : Window
{
    public OverlayWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Apply();
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
    }

    public IEnumerable<Row> Rows { set => List.ItemsSource = value; }
    public string Header { set => HeaderText.Text = value; }

    bool movable;

    /// <summary>Movable = normal window you can drag; otherwise clicks go to the game underneath.
    /// Remembered, so it also works before the window is first shown.</summary>
    public void SetMovable(bool value)
    {
        movable = value;
        if (new WindowInteropHelper(this).Handle != IntPtr.Zero) Apply();
    }

    void Apply() => WindowStyles.Apply(this, !movable);
}
