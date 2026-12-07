using CommunityToolkit.Mvvm.ComponentModel;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>
/// One tab of the document area (like Visual Studio's editor tabs): an asset conversation, the map painter, the
/// pixel editor, the development tools, a file… <see cref="Key"/> identifies it, so opening the same thing again
/// just activates the existing tab.
/// </summary>
public abstract partial class DocumentViewModel : ObservableObject
{
    /// <summary>Unique per thing shown ("asset:&lt;id&gt;", "paint:&lt;conversation id&gt;", "file:&lt;path&gt;"…).</summary>
    public abstract string Key { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabTitle))]
    private string _title = "";

    /// <summary>Tooltip of the tab (full path, what it is…).</summary>
    [ObservableProperty] private string? _toolTip;

    /// <summary>Unsaved changes: the tab shows ● and closing asks first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabTitle))]
    private bool _isDirty;

    [ObservableProperty] private bool _isActive;

    public string TabTitle => IsDirty ? Title + " ●" : Title;

    /// <summary>Small glyph of the tab (SVG path data in a 16×16 box).</summary>
    public virtual string IconData => "M3,1 h7 l3,3 v11 h-10 z";

    /// <summary>The conversation this tab works on, if any (menus act on it: Enviar ao jogo, Parar o Claude…).</summary>
    public virtual ProjectViewModel? Conversation => null;

    /// <summary>Asked before the tab closes (e.g. unsaved changes). False keeps it open.</summary>
    public virtual Task<bool> CanCloseAsync() => Task.FromResult(true);

    /// <summary>The tab was closed: release watchers, timers…</summary>
    public virtual void OnClosed() { }
}

/// <summary>Tab of an asset: its conversation flow (chat + versions/map/repository), the old main content.</summary>
public sealed class AssetDocument : DocumentViewModel
{
    public AssetDocument(AssetItem item, AssetViewModel asset)
    {
        Item = item;
        Asset = asset;
        Title = item.Name;
        ToolTip = $"{item.KindLabel} · {item.Name}";
        asset.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AssetViewModel.Name)) Title = item.Name;
            if (e.PropertyName is nameof(AssetViewModel.Current)) OnPropertyChanged(nameof(Conversation));
        };
    }

    public AssetItem Item { get; }
    public AssetViewModel Asset { get; }
    public override string Key => "asset:" + Item.Project.Id;
    public override ProjectViewModel? Conversation => Asset.Current;

    public override string IconData => Item.Kind switch
    {
        Core.Projects.AssetKind.Map => "M1,3 l4,-2 l6,2 l4,-2 v12 l-4,2 l-6,-2 l-4,2 z M5,1 v12 M11,3 v12",
        Core.Projects.AssetKind.Dev => "M5,4 l-4,4 l4,4 M11,4 l4,4 l-4,4",
        _ => "M2,2 h12 v12 h-12 z M5,6 h2 v2 h-2 z M9,6 h2 v2 h-2 z M5,10 h6",
    };

    public void Rename() => Title = Item.Name;
}
