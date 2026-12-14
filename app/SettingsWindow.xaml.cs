using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace Rootlet.App;

public partial class SettingsWindow : Window
{
    public HotkeySetting Hotkey { get; private set; }
    public bool ShowStatusMessages => ShowStatus.IsChecked == true;

    public SettingsWindow(AppSettings current)
    {
        InitializeComponent();
        Hotkey = current.Hotkey;
        Box.Text = Hotkey.ToString();
        ShowStatus.IsChecked = current.ShowStatus;
        Box.PreviewKeyDown += OnKey;
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.ImeProcessed or Key.None) return; // wait for the real key
        var m = Keyboard.Modifiers;
        var mods = (m.HasFlag(ModifierKeys.Alt) ? 1 : 0) | (m.HasFlag(ModifierKeys.Control) ? 2 : 0)
                 | (m.HasFlag(ModifierKeys.Shift) ? 4 : 0) | (m.HasFlag(ModifierKeys.Windows) ? 8 : 0);
        if (mods == 0) return; // a bare key would steal it from the game
        Hotkey = new HotkeySetting(mods, KeyInterop.VirtualKeyFromKey(key));
        Box.Text = Hotkey.ToString();
    }

    void Save_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
