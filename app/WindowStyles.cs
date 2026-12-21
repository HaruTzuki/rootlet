using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Rootlet.App;

/// <summary>Window styles shared by the overlay and the pop-up: never takes focus, no taskbar button, optionally click-through.</summary>
static class WindowStyles
{
    const int GwlExStyle = -20, Transparent = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000;
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong(IntPtr hWnd, int index, int value);

    /// <summary>Call once the window has a handle (SourceInitialized). Click-through: the mouse goes to the game underneath.</summary>
    public static void Apply(Window window, bool clickThrough)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var style = GetWindowLong(hwnd, GwlExStyle) | ToolWindow | NoActivate;
        SetWindowLong(hwnd, GwlExStyle, clickThrough ? style | Transparent : style & ~Transparent);
    }
}
