using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace Rootlet.App;

/// <summary>Transparent, always-on-top window the mouse passes through (no injection into the game).
/// Only visible over the game in windowed/borderless mode, not exclusive fullscreen.</summary>
public partial class OverlayWindow : Window
{
    const int GwlExStyle = -20, Transparent = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000;
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong(IntPtr hWnd, int index, int value);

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

    void Apply()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var style = GetWindowLong(hwnd, GwlExStyle) | ToolWindow | NoActivate;
        SetWindowLong(hwnd, GwlExStyle, movable ? style & ~Transparent : style | Transparent);
    }
}
