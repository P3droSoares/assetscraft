using System.Text.Json;
using Avalonia;
using Avalonia.Styling;
using AssetsCraft.Core.Projects;

namespace AssetsCraft.Desktop;

/// <summary>Light / Dark / System appearance, applied live and remembered in ui.json in the app data folder.</summary>
public static class Appearance
{
    public enum Mode { Light, Dark, System }

    private static string FilePath => Path.Combine(AssetsCraftOptions.DefaultDataRoot, "ui.json");

    public static Mode Current { get; private set; } = Mode.Dark;

    public static event Action? Changed;

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath)
                && JsonDocument.Parse(File.ReadAllText(FilePath)).RootElement.TryGetProperty("theme", out var t)
                && Enum.TryParse<Mode>(t.GetString(), true, out var m))
                Current = m;
        }
        catch { /* keep the default */ }
        // ASSETSCRAFT_THEME=dark|light|system forces one (snapshots)
        if (Enum.TryParse<Mode>(Environment.GetEnvironmentVariable("ASSETSCRAFT_THEME"), true, out var forced))
            Current = forced;
        Apply();
    }

    public static void Set(Mode mode)
    {
        Current = mode;
        Apply();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(new { theme = mode.ToString().ToLowerInvariant() }));
        }
        catch { /* not fatal */ }
    }

    /// <summary>Flips between light and dark (from System it goes to the opposite of what is showing).</summary>
    public static void Toggle() => Set(IsDark ? Mode.Light : Mode.Dark);

    public static bool IsDark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    private static void Apply()
    {
        if (Application.Current is not { } app) return;
        app.RequestedThemeVariant = Current switch
        {
            Mode.Dark => ThemeVariant.Dark,
            Mode.System => ThemeVariant.Default,
            Mode.Light => ThemeVariant.Light,
            _ => ThemeVariant.Dark,
        };
        Changed?.Invoke();
        // custom-drawn canvases read theme colors at render time: redraw them
        if (app.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d)
            foreach (var w in d.Windows)
                foreach (var v in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(w))
                    v.InvalidateVisual();
    }
}
