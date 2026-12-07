using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>
/// The Desenvolvimento tab is the agent's workplace: the chat of a code conversation fills the middle (Claude reads,
/// edits and builds the game), with the build output and error list below. Git lives in the Alterações do Git window.
/// </summary>
public sealed partial class DevToolsDocument
{
    /// <summary>Code conversation shown in the middle.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Chat), nameof(Conversation), nameof(HasChat), nameof(HasNoChat))]
    private AssetItem? _activeConversation;

    /// <summary>The conversation's view model (chat, attachments, Claude state).</summary>
    public ProjectViewModel? Chat => ActiveConversation is { } a ? _owner.AssetViewModelFor(a).Current : null;
    public override ProjectViewModel? Conversation => Chat;
    public bool HasChat => Chat is not null;
    public bool HasNoChat => Chat is null;

    partial void OnActiveConversationChanged(AssetItem? value)
    {
        Title = value is null ? "Desenvolvimento · " + Game.Name : "Desenvolvimento · " + value.Name;
        ConversationChanged?.Invoke(value);
    }

    /// <summary>Raised when the conversation in the middle changes (the Explorador follows it).</summary>
    public event Action<AssetItem?>? ConversationChanged;

    /// <summary>Picks the newest code conversation when none is shown yet.</summary>
    public void EnsureConversation()
    {
        if (ActiveConversation is not null) return;
        RefreshConversationList();
        ActiveConversation = Conversations.FirstOrDefault();
    }

    public void RefreshConversationList() => RefreshConversations();

    [RelayCommand]
    private void ShowGitChanges() => _owner.ShowGitChangesPane();
}
