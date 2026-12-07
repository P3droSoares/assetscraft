using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Projects;
using AssetsCraft.Core.Sessions;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>Hooks a conversation view model needs from the asset it belongs to.</summary>
public interface IAssetFlow
{
    /// <summary>"Animar vN →": opens (or starts) the animation step from that version of the sprite.</summary>
    Task AnimateAsync(ProjectViewModel sprite);
    Task<bool> ConfirmAsync(string title, string body, string confirm);
    /// <summary>Files of a conversation changed (new version, sent to the game…).</summary>
    void OnFilesChanged();
    /// <summary>Shows another conversation of this asset (from a milestone link in the chat).</summary>
    void Open(string conversationId);
    /// <summary>Right click on a map cell: a new tile studio conversation for that tile.</summary>
    Task OpenTileStudioAsync(ProjectViewModel map, TileEditTarget target, Action<string> writeImages);
    /// <summary>Tile studio: puts that version of the tile back into its map (new map version).</summary>
    Task<(bool Ok, string Message)> ApplyTileEditAsync(ProjectViewModel studio, string versionPath);
    /// <summary>Opens a tool tab for that conversation: "paint" (map painter), "pixels" (pixel editor), "dev" (development tools).</summary>
    void OpenTool(ProjectViewModel conv, string tool);
    /// <summary>Game sprite (from the library): a Desenvolvimento conversation puts that version into the game's art code.</summary>
    Task<(bool Ok, string Message)> SendGameSpriteAsync(ProjectViewModel sprite, string versionPath);
}

/// <summary>
/// The open asset: the conversation of the current step. The flow's milestones (Descrever → Refinar → Animar →
/// Enviar) are recorded in each chat's history, with links between the sprite and its animations. Describe/Refine are the sprite's own conversation; Animar is an animation conversation that
/// starts from an approved version of the sprite. The user never has to switch sections to go forward.
/// </summary>
public sealed partial class AssetViewModel : ObservableObject, IAssetFlow
{
    private readonly MainWindowViewModel _owner;

    public AssetViewModel(AssetItem asset, MainWindowViewModel owner)
    {
        Asset = asset;
        _owner = owner;
        // reopen where the user left off: the newest animation if there is one, otherwise the sprite itself
        _current = _owner.ViewModelFor(asset.Animations.FirstOrDefault() ?? asset.Root, this);
        _shownAnimation = Current.IsAnimation ? asset.Animations.FirstOrDefault() : null;
        RefreshAnimationChoices();
        RefreshSteps();
    }

    public AssetItem Asset { get; }
    public string Name => Asset.Name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShowingAnimation), nameof(BaseText))]
    private ProjectViewModel _current;

    /// <summary>Animation conversation shown in the Animar step (a sprite can be animated from several versions).</summary>
    [ObservableProperty] private ConversationItem? _shownAnimation;

    public ObservableCollection<AnimationChoice> AnimationChoices { get; } = [];
    public bool HasManyAnimationChoices => AnimationChoices.Count > 1;

    [ObservableProperty] private AnimationChoice? _selectedAnimationChoice;

    public bool IsShowingAnimation => Current.IsAnimation;
    public string BaseText => Current.Project.BaseSpriteName is { } b ? $"base {ProjectViewModel.VersionOf(b)}" : "";

    public void NotifyRenamed() => OnPropertyChanged(nameof(Name));

    partial void OnSelectedAnimationChoiceChanged(AnimationChoice? value)
    {
        if (value is not null && value.Item != ShownAnimation) Show(value.Item);
    }

    private void RefreshAnimationChoices()
    {
        AnimationChoices.Clear();
        foreach (var a in Asset.Animations) AnimationChoices.Add(new AnimationChoice(a));
        SelectedAnimationChoice = AnimationChoices.FirstOrDefault(c => c.Item == ShownAnimation);
        OnPropertyChanged(nameof(HasManyAnimationChoices));
    }

    private void Show(ConversationItem item)
    {
        Current = _owner.ViewModelFor(item, this);
        ShownAnimation = Current.IsAnimation ? item : ShownAnimation;
        SelectedAnimationChoice = AnimationChoices.FirstOrDefault(c => c.Item == ShownAnimation);
        RefreshSteps();
        _owner.RequestComposerFocus();
    }

    /// <summary>Progress of the asset (shown in the sidebar) after its files changed.</summary>
    public void RefreshSteps() => Asset.RefreshState();

    // ------------------------------------------------------------------ IAssetFlow

    public async Task AnimateAsync(ProjectViewModel sprite)
    {
        if (!Asset.CanAnimate || sprite.SelectedSprite is not { } version) return;

        // same base version already animated: just go there
        var same = Asset.Animations.FirstOrDefault(a => a.Project.BaseSpriteName == version.Name);
        if (same is not null)
        {
            Show(same);
            return;
        }
        if (Asset.Animations.FirstOrDefault() is { } previous && previous.Project.BaseSpriteName is { } oldBase)
        {
            var ok = await ConfirmAsync(
                $"Animar a partir da {version.VersionLabel}?",
                $"As animações atuais partem da {ProjectViewModel.VersionOf(oldBase)}. Começar novas animações com a {version.VersionLabel} " +
                "como base? As animações atuais continuam salvas e você troca entre elas no topo da etapa Animar.",
                $"Animar a {version.VersionLabel}");
            if (!ok)
            {
                Show(previous);
                return;
            }
        }

        var created = await _owner.CreateAnimationAsync(Asset, version.FullPath);
        if (created is null) return;
        sprite.Session.AddMilestone(Milestones.Animate, $"Animar · animações a partir da {version.Name}", created.Project.Id);
        ShownAnimation = created;
        RefreshAnimationChoices();
        Show(created);
    }

    public void Open(string conversationId)
    {
        var item = Asset.Root.Project.Id == conversationId ? Asset.Root
            : Asset.Animations.FirstOrDefault(a => a.Project.Id == conversationId);
        if (item is not null) Show(item);
    }

    public void OpenTool(ProjectViewModel conv, string tool) => _owner.OpenTool(conv, tool);

    public Task OpenTileStudioAsync(ProjectViewModel map, TileEditTarget target, Action<string> writeImages) =>
        _owner.CreateTileStudioAsync(map, target, writeImages);

    public Task<(bool Ok, string Message)> ApplyTileEditAsync(ProjectViewModel studio, string versionPath) =>
        _owner.ApplyTileEditAsync(studio, versionPath);

    public Task<(bool Ok, string Message)> SendGameSpriteAsync(ProjectViewModel sprite, string versionPath) =>
        _owner.SendGameSpriteAsync(sprite, versionPath);

    public Task<bool> ConfirmAsync(string title, string body, string confirm) =>
        _owner.Confirm?.Invoke(title, body, confirm) ?? Task.FromResult(false);

    public void OnFilesChanged()
    {
        // the conversation view model reports its files while being built, before Current is set
        if (Current is not null) RefreshSteps();
    }

    // ------------------------------------------------------------------ header menu

    [RelayCommand]
    private void Rename() => _owner.BeginRename(Asset);

    [RelayCommand]
    private void Delete() => _owner.DeleteAssetCommand.Execute(Asset);
}

public sealed record AnimationChoice(ConversationItem Item)
{
    public string Label => Item.Project.BaseSpriteName is { } b ? $"Base {ProjectViewModel.VersionOf(b)}" : Item.Name;
}
