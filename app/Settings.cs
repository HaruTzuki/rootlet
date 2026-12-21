using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace Rootlet.App;

/// <summary>Win32 modifier flags (Alt=1, Ctrl=2, Shift=4, Win=8) and a virtual-key code, as RegisterHotKey wants them.</summary>
public record HotkeySetting(int Modifiers, int Key)
{
    public static readonly HotkeySetting Default = new(2 | 4, 0x4F); // Ctrl+Shift+O

    public override string ToString() => string.Join("+", new[]
    {
        (Modifiers & 2) != 0 ? "Ctrl" : null,
        (Modifiers & 1) != 0 ? "Alt" : null,
        (Modifiers & 4) != 0 ? "Shift" : null,
        (Modifiers & 8) != 0 ? "Win" : null,
        KeyInterop.KeyFromVirtualKey(Key).ToString(),
    }.Where(p => p != null));
}

/// <summary>Everything the user can change. Flat on purpose: an older file with only the hotkey still loads (rest = defaults).</summary>
public record AppSettings(int Modifiers = 2 | 4, int Key = 0x4F, bool ShowStatus = true,
    int? Character = null, int[]? Goals = null, bool OverlayOn = false, double? OverlayLeft = null, double? OverlayTop = null,
    ArtifactRule[]? Rules = null, bool ArtifactToasts = true)
{
    [JsonIgnore] public HotkeySetting Hotkey => new(Modifiers, Key);
}

/// <summary>%APPDATA%\Rootlet\settings.json. A missing or broken file just means defaults.</summary>
public static class Settings
{
    static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rootlet", "settings.json");

    public static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public static void Save(AppSettings s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(s));
    }
}
