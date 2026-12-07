using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Projects;
using AssetsCraft.Core.Sessions;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>
/// Sections of the sidebar: Assets (sprites, maps…) and Desenvolvimento, where the user programs the game with Claude
/// (conversations whose Claude works in the game repository).
/// </summary>
public sealed partial class MainWindowViewModel
{
    public static readonly string[] SectionNames = ["Assets", "Desenvolvimento"];
    public IReadOnlyList<string> SectionList => SectionNames;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDevSection), nameof(IsAssetSection), nameof(ListTitle), nameof(ShowWelcome), nameof(ShowDevWelcome))]
    private int _sectionIndex;

    public bool IsDevSection => SectionIndex == 1;
    public bool IsAssetSection => !IsDevSection;
    public string ListTitle => IsDevSection ? "Conversas de código" : "Assets do jogo";
    public bool ShowDevWelcome => HasGame && IsDevSection && HasNoDocuments;

    /// <summary>Which list an asset belongs to.</summary>
    private bool InSection(AssetItem a) => (a.Kind == AssetKind.Dev) == IsDevSection;

    partial void OnSectionIndexChanged(int value)
    {
        // each section remembers what was open in it
        var keep = value == 1 ? _lastDev : _lastAsset;
        RefreshAssets();
        if (keep is not null && Assets.Contains(keep)) SelectedAsset = keep;
        // choosing Desenvolvimento opens its tools tab (changes, diff, build, commit, history)
        if (value == 1 && HasGame) OpenDevTools();
    }

    private AssetItem? _lastAsset, _lastDev;

    private void RememberSelection(AssetItem? value)
    {
        if (value is null) return;
        if (value.Kind == AssetKind.Dev) _lastDev = value;
        else _lastAsset = value;
    }

    /// <summary>New Desenvolvimento conversation in the active game (an untouched empty one is reused).</summary>
    [RelayCommand]
    private async Task NewDev()
    {
        Error = null;
        if (ActiveGame is not { } game)
        {
            await LinkGame();
            if (ActiveGame is null) return;
            game = ActiveGame;
        }
        SectionIndex = 1;
        var empty = Assets.FirstOrDefault(a => a.Kind == AssetKind.Dev && a.Project.AutoName
            && !_sessions.Get(a.Project).Messages.Any(m => m.Role == ChatRole.User));
        if (empty is not null)
        {
            SelectedAsset = empty;
            FocusComposerRequested?.Invoke();
            return;
        }
        try
        {
            var project = await Task.Run(() => _store.CreateDev(game));
            var asset = new AssetItem(Track(new ConversationItem(project)), this);
            asset.RefreshState();
            _allAssets.Add(asset);
            RefreshAssets();
            SelectedAsset = asset;
            FocusComposerRequested?.Invoke();
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }
}
