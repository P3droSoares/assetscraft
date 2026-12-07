using CommunityToolkit.Mvvm.Input;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>Status bar, git actions of the linked game and the Desenvolvimento tools tab.</summary>
public sealed partial class MainWindowViewModel
{
    private StatusBarViewModel? _statusBar;

    public StatusBarViewModel StatusBar => _statusBar ??= new StatusBarViewModel(this);

    /// <summary>Set by the view: shows the commit dialog for a repository folder; true = committed.</summary>
    public Func<string, Task<bool>>? ShowCommitDialog { get; set; }

    /// <summary>Opens (or activates) the development tools tab of the linked game.</summary>
    public DevToolsDocument? OpenDevTools()
    {
        if (ActiveGame is not { } game) return null;
        var key = "devtools:" + game.Id;
        if (Documents.FirstOrDefault(d => d.Key == key) is DevToolsDocument open)
        {
            ActiveDocument = open;
            return open;
        }
        var doc = new DevToolsDocument(this, game);
        DevToolsOpened?.Invoke(doc);
        doc.EnsureConversation();
        doc.ConversationChanged += item =>
        {
            if (ActiveDocument != doc || item is null || !Assets.Contains(item)) return;
            _syncingSelection = true;
            SelectedAsset = item;
            _syncingSelection = false;
        };
        return (DevToolsDocument)OpenDocument(doc);
    }

    /// <summary>A code conversation opens inside the Desenvolvimento tab (chat in the middle), not in a tab of its own.</summary>
    public DevToolsDocument? OpenDevConversation(AssetItem item)
    {
        var doc = OpenDevTools();
        if (doc is null) return null;
        doc.RefreshConversationList();
        doc.ActiveConversation = item;
        return doc;
    }

    /// <summary>Raised when a new tools tab is created, so its delegates (open file, conversations) can be wired.</summary>
    public event Action<DevToolsDocument>? DevToolsOpened;

    [RelayCommand]
    private void OpenDevToolsTab() => OpenDevTools();

    [RelayCommand]
    private async Task CommitChanges()
    {
        if (ActiveGame is not { } game || ShowCommitDialog is null) return;
        if (await ShowCommitDialog(game.Path)) await StatusBar.RefreshGitAsync();
    }

    [RelayCommand]
    private Task Push() => StatusBar.RunAsync("Push", g => g.PushAsync());

    [RelayCommand]
    private Task Pull() => StatusBar.RunAsync("Pull", g => g.PullAsync());

    [RelayCommand]
    private Task Fetch() => StatusBar.RunAsync("Fetch", g => g.FetchAsync());
}
