using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>Opening the tool tabs that work on a conversation (map painter) and going back to its asset tab.</summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>The map's tools live in its own section: shows the map conversation with that tool picked.</summary>
    public void UseMapTool(ProjectViewModel map, MapTool tool) => UseMapTool(map, tool.ToString());

    /// <summary>Same, by name: "Collision"/"Relief" pick the pencil in that view.</summary>
    public void UseMapTool(ProjectViewModel map, string tool)
    {
        if (!map.IsMap) return;
        OpenConversationTab(map);
        map.MapTabIndex = 0;
        map.SetMapToolCommand.Execute(tool);
    }

    [RelayCommand]
    private void OpenMapPainterForCurrent()
    {
        if (Conv is { IsMap: true } map) UseMapTool(map, MapTool.Stamp);
        else if (SelectedAsset is { Kind: Core.Projects.AssetKind.Map } item) UseMapTool(AssetViewModelFor(item).Current, MapTool.Stamp);
    }

    /// <summary>Tool tabs asked from inside a conversation (buttons in the asset tab, cell menu…).</summary>
    public void OpenTool(ProjectViewModel conv, string tool)
    {
        switch (tool)
        {
            case "paint": UseMapTool(conv, MapTool.Stamp); break;
            case "collision": UseMapTool(conv, "Collision"); break;
            case "relief": UseMapTool(conv, "Relief"); break;
            case "pixels": OpenPixelEditor(conv); break;
            case "dev": OpenDevTools(); break;
        }
    }

    /// <summary>The development tools tab reaches files and code conversations through these.</summary>
    private void HookDocuments()
    {
        StatusBar.ShowGitChanges = ShowGitChangesPane;
        GitChanges.SetActive(false);
        DevToolsOpened += WireDevTools;
    }

    private void WireDevTools(DevToolsDocument d)
    {
        d.OpenFile = OpenFileDocument;
        d.DevConversations = () => _allAssets.Where(a => a.Kind == Core.Projects.AssetKind.Dev && a.Project.GameId == ActiveGame?.Id)
            .OrderByDescending(a => a.UpdatedAt);
        d.OpenConversation = a => d.ActiveConversation = a;
        d.NewConversation = () => NewDevCommand.Execute(null);
    }

    /// <summary>Debug snapshots only: pixel editor on any sprite/tile conversation.</summary>
    internal void DebugOpenMapTool(string tool)
    {
        var item = _allAssets.FirstOrDefault(a => a.Kind is Core.Projects.AssetKind.Map);
        if (item is not null && AssetViewModelFor(item).Current is { } conv) OpenTool(conv, tool);
    }

    internal void DebugOpenAnyPixelEditor()
    {
        var item = _allAssets.FirstOrDefault(a => a.Kind is Core.Projects.AssetKind.Sprite or Core.Projects.AssetKind.Tile);
        if (item is not null) OpenPixelEditor(AssetViewModelFor(item).Current);
    }

    [RelayCommand]
    private void OpenAssetTab(AssetItem? item)
    {
        if (item is not null) OpenAsset(item);
    }

    /// <summary>Explorador › right click on an asset: open its tool tab directly.</summary>
    [RelayCommand]
    private void OpenAssetTool(AssetItem? item)
    {
        if (item is null) return;
        var conv = AssetViewModelFor(item).Current;
        switch (item.Kind)
        {
            case Core.Projects.AssetKind.Map: UseMapTool(conv, MapTool.Stamp); break;
            case Core.Projects.AssetKind.Dev: OpenDevTools(); break;
            default: OpenPixelEditor(conv); break;
        }
    }

    /// <summary>Shows/hides a docked pane ("host:pane", e.g. "main:files").</summary>
    [RelayCommand]
    private void TogglePane(string? id)
    {
        if (id?.Split(':') is not [var host, var pane]) return;
        DockLayoutStore.SetHidden(host, pane, !DockLayoutStore.IsHidden(host, pane));
    }

    /// <summary>Right tool window: 0 = Assets, 1 = Arquivos, 2 = Alterações do Git (tabs at its bottom, like Visual Studio).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAssetsTab), nameof(IsFilesTab), nameof(IsGitTab), nameof(RightPaneTitle), nameof(IsSidebarVisible))]
    private int _rightPaneTab;

    public static readonly string[] RightPaneTabNames = ["Assets", "Arquivos", "Alterações do Git"];
    public IReadOnlyList<string> RightPaneTabs => RightPaneTabNames;
    public bool IsAssetsTab => RightPaneTab == 0;
    public bool IsFilesTab => RightPaneTab == 1;
    public bool IsGitTab => RightPaneTab == 2;
    public string RightPaneTitle => RightPaneTabNames[Math.Clamp(RightPaneTab, 0, RightPaneTabNames.Length - 1)];

    partial void OnRightPaneTabChanged(int value) => GitChanges.SetActive(value == 2);

    /// <summary>Shows the Alterações do Git window (status bar ✎, Git menu, Desenvolvimento tab).</summary>
    [RelayCommand]
    public void ShowGitChangesPane()
    {
        DockLayoutStore.SetHidden("main", "files", false);
        RightPaneTab = 2;
    }

    [RelayCommand]
    private void ShowFilesPane()
    {
        DockLayoutStore.SetHidden("main", "files", false);
        RightPaneTab = 1;
    }

    /// <summary>Shows the Assets window (the list of the game's assets and code conversations).</summary>
    [RelayCommand]
    private void ShowAssetsPane()
    {
        DockLayoutStore.SetHidden("main", "files", false);
        RightPaneTab = 0;
    }

    public bool IsFilesPaneVisible => !DockLayoutStore.IsHidden("main", "files");

    /// <summary>Back from a tool tab to the asset that owns the conversation.</summary>
    public void OpenConversationTab(ProjectViewModel conv)
    {
        var item = _allAssets.FirstOrDefault(a => a.Conversations.Any(c => c.Project.Id == conv.Project.Id));
        if (item is null) return;
        var doc = OpenAsset(item);
        var conversation = item.Conversations.First(c => c.Project.Id == conv.Project.Id);
        doc.Asset.Open(conversation.Project.Id);
    }
}
