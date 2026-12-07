using System.Text.Json;

namespace AssetsCraft.Desktop.ViewModels;

public enum DockSide { Left, Right, Top, Bottom }

/// <summary>Where one tool pane sits in its host (dock side, size, order from the outside in, hidden, floating).</summary>
public sealed class PaneState
{
    public DockSide Side { get; set; } = DockSide.Right;
    public double Size { get; set; } = 320;
    /// <summary>Smaller = closer to the host's edge (docked first, takes the whole height/width).</summary>
    public int Order { get; set; }
    public bool Hidden { get; set; }
    public bool Floating { get; set; }
    public double FloatX { get; set; } = double.NaN;
    public double FloatY { get; set; } = double.NaN;
    public double FloatWidth { get; set; }
    public double FloatHeight { get; set; }
}

/// <summary>
/// Layout of the dockable panes, per host ("main", "project-map"…), saved in the app data folder so the app opens
/// the way the user left it. Hosts listen to <see cref="Changed"/> to rebuild when a menu changes the layout.
/// </summary>
public static class DockLayoutStore
{
    private static Dictionary<string, Dictionary<string, PaneState>>? _data;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>A host's layout changed (null = every host).</summary>
    public static event Action<string?>? Changed;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
        "AssetsCraft", "layout.json");

    private static Dictionary<string, Dictionary<string, PaneState>> Data
    {
        get
        {
            if (_data is not null) return _data;
            try
            {
                _data = File.Exists(FilePath)
                    ? JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, PaneState>>>(File.ReadAllText(FilePath), Json)
                    : null;
            }
            catch
            {
                _data = null; // broken file: start from the defaults
            }
            return _data ??= [];
        }
    }

    public static PaneState Get(string host, string pane, Func<PaneState> defaults)
    {
        if (!Data.TryGetValue(host, out var panes)) Data[host] = panes = [];
        if (!panes.TryGetValue(pane, out var state)) panes[pane] = state = defaults();
        return state;
    }

    public static bool IsHidden(string host, string pane) =>
        Data.TryGetValue(host, out var panes) && panes.TryGetValue(pane, out var s) && s.Hidden;

    public static void SetHidden(string host, string pane, bool hidden)
    {
        if (!Data.TryGetValue(host, out var panes) || !panes.TryGetValue(pane, out var s))
        {
            if (!hidden) return;
            if (!Data.TryGetValue(host, out panes)) Data[host] = panes = [];
            panes[pane] = s = new PaneState { Side = DockSide.Left, Size = 260 };
        }
        s.Hidden = hidden;
        Save();
        Changed?.Invoke(host);
    }

    /// <summary>Shows every hidden pane of every host (Exibir › Mostrar todos os painéis).</summary>
    public static void ShowAll()
    {
        foreach (var s in Data.Values.SelectMany(p => p.Values)) s.Hidden = false;
        Save();
        Changed?.Invoke(null);
    }

    /// <summary>Back to the default layout (Exibir › Redefinir layout).</summary>
    public static void Reset()
    {
        Data.Clear();
        Save();
        Changed?.Invoke(null);
    }

    public static void Notify(string host)
    {
        Save();
        Changed?.Invoke(host);
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Data, Json));
        }
        catch
        {
            // read-only disk etc.: the layout just isn't remembered
        }
    }
}
