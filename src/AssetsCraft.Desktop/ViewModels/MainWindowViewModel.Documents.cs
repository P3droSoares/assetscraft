using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>
/// Document tabs (Visual Studio style). Every editor opens as a tab: asset conversations, the map painter, the
/// pixel editor, the development tools, files from the Arquivos pane. <see cref="OpenDocument"/> activates an existing
/// tab with the same key instead of opening a second one.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private bool _syncingSelection;
    private DocumentViewModel? _watchedDoc;

    public ObservableCollection<DocumentViewModel> Documents { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDocuments), nameof(HasNoDocuments))]
    private DocumentViewModel? _activeDocument;

    public bool HasDocuments => ActiveDocument is not null;
    public bool HasNoDocuments => ActiveDocument is null;

    /// <summary>Opens a tab (or activates the one with the same key) and returns the tab shown.</summary>
    public DocumentViewModel OpenDocument(DocumentViewModel doc)
    {
        var existing = Documents.FirstOrDefault(d => d.Key == doc.Key);
        if (existing is null)
        {
            var at = ActiveDocument is null ? Documents.Count : Documents.IndexOf(ActiveDocument) + 1;
            Documents.Insert(Math.Clamp(at, 0, Documents.Count), doc);
            existing = doc;
        }
        ActiveDocument = existing;
        return existing;
    }

    /// <summary>Opens the asset's tab (the conversation flow).</summary>
    public AssetDocument OpenAsset(AssetItem item)
    {
        var key = "asset:" + item.Project.Id;
        if (Documents.FirstOrDefault(d => d.Key == key) is AssetDocument open)
        {
            ActiveDocument = open;
            return open;
        }
        return (AssetDocument)OpenDocument(new AssetDocument(item, AssetViewModelFor(item)));
    }

    partial void OnActiveDocumentChanged(DocumentViewModel? oldValue, DocumentViewModel? newValue)
    {
        foreach (var d in Documents) d.IsActive = d == newValue;
        if (_watchedDoc is not null) _watchedDoc.PropertyChanged -= OnActiveDocPropertyChanged;
        _watchedDoc = newValue;
        if (newValue is not null) newValue.PropertyChanged += OnActiveDocPropertyChanged;

        // the Explorador follows the tab (without reopening it)
        _syncingSelection = true;
        try
        {
            if (newValue is AssetDocument a)
            {
                a.Asset.RefreshSteps();
                Current = a.Asset;
                if (Assets.Contains(a.Item)) SelectedAsset = a.Item;
            }
            else if (newValue is DevToolsDocument dev)
            {
                Current = null;
                if (dev.ActiveConversation is { } c && Assets.Contains(c)) SelectedAsset = c;
            }
            else Current = null;
        }
        finally
        {
            _syncingSelection = false;
        }
        NotifyConv();
        OnPropertyChanged(nameof(ShowWelcome));
        OnPropertyChanged(nameof(ShowDevWelcome));
    }

    private void OnActiveDocPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentViewModel.Conversation)) NotifyConv();
    }

    /// <summary>Removes a tab without asking (asset deleted, game switched…).</summary>
    public void RemoveDocument(DocumentViewModel doc)
    {
        var index = Documents.IndexOf(doc);
        if (index < 0) return;
        Documents.RemoveAt(index);
        doc.OnClosed();
        if (ActiveDocument == doc)
            ActiveDocument = Documents.Count == 0 ? null : Documents[Math.Clamp(index - 1, 0, Documents.Count - 1)];
        if (doc is AssetDocument a && SelectedAsset == a.Item && ActiveDocument is not AssetDocument)
        {
            _syncingSelection = true;
            SelectedAsset = null;
            _syncingSelection = false;
        }
    }

    [RelayCommand]
    private async Task CloseDocument(DocumentViewModel? doc)
    {
        doc ??= ActiveDocument;
        if (doc is null || !await doc.CanCloseAsync()) return;
        RemoveDocument(doc);
    }

    [RelayCommand]
    private async Task CloseOtherDocuments(DocumentViewModel? keep)
    {
        keep ??= ActiveDocument;
        foreach (var d in Documents.Where(d => d != keep).ToList())
            if (await d.CanCloseAsync()) RemoveDocument(d);
        if (keep is not null) ActiveDocument = keep;
    }

    [RelayCommand]
    private async Task CloseAllDocuments()
    {
        foreach (var d in Documents.ToList())
            if (await d.CanCloseAsync()) RemoveDocument(d);
    }

    [RelayCommand]
    private void ActivateDocument(DocumentViewModel? doc)
    {
        if (doc is not null) ActiveDocument = doc;
    }

    [RelayCommand]
    private void StepDocument(string? delta)
    {
        if (Documents.Count == 0) return;
        var i = ActiveDocument is null ? 0 : Documents.IndexOf(ActiveDocument);
        var d = delta == "-1" ? -1 : 1;
        ActiveDocument = Documents[((i + d) % Documents.Count + Documents.Count) % Documents.Count];
    }

    /// <summary>Tabs of another game make no sense after switching projects.</summary>
    private void CloseGameDocuments()
    {
        foreach (var d in Documents.ToList()) RemoveDocument(d);
    }
}
