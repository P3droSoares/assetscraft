using System.Text.Json;
using Avalonia;
using Avalonia.Styling;
using AssetsCraft.Core.Projects;

namespace AssetsCraft.Desktop;

/// <summary>
/// Light / Dark / System appearance, applied live, and the map's mouse wheel preference (as Tiled's "mouse wheel zooms
/// by default"), remembered in ui.json in the app data folder.
/// </summary>
public static class Appearance
{
    public enum Mode { Light, Dark, System }

    private static string FilePath => Path.Combine(AssetsCraftOptions.DefaultDataRoot, "ui.json");

    public static Mode Current { get; private set; } = Mode.Dark;

    public static event Action? Changed;

    /// <summary>The wheel zooms the map (Ctrl+wheel scrolls) instead of scrolling it (Ctrl+wheel zooms, Tiled's default).</summary>
    public static bool WheelZooms { get; private set; }

    public static void SetWheelZooms(bool zooms)
    {
        WheelZooms = zooms;
        Save();
    }

    /// <summary>The map's side panel as the user dragged it: width and the layers' height (0 = the default).</summary>
    public static double MapPanelWidth { get; private set; }
    public static double MapLayersHeight { get; private set; }

    public static void SetMapPanel(double width, double layersHeight)
    {
        if (!double.IsNaN(width)) MapPanelWidth = Math.Round(width);
        if (!double.IsNaN(layersHeight)) MapLayersHeight = Math.Round(layersHeight);
        Save();
    }

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var root = JsonDocument.Parse(File.ReadAllText(FilePath)).RootElement;
                if (root.TryGetProperty("theme", out var t) && Enum.TryParse<Mode>(t.GetString(), true, out var m)) Current = m;
                if (root.TryGetProperty("wheelZooms", out var w) && w.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    WheelZooms = w.GetBoolean();
                if (root.TryGetProperty("mapPanelWidth", out var pw) && pw.TryGetDouble(out var width)) MapPanelWidth = width;
                if (root.TryGetProperty("mapLayersHeight", out var lh) && lh.TryGetDouble(out var height)) MapLayersHeight = height;
            }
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
        Save();
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(new
            {
                theme = Current.ToString().ToLowerInvariant(),
                wheelZooms = WheelZooms,
                mapPanelWidth = MapPanelWidth,
                mapLayersHeight = MapLayersHeight,
            }));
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
