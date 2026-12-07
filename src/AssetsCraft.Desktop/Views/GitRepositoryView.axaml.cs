using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using AssetsCraft.Desktop.ViewModels;

namespace AssetsCraft.Desktop.Views;

/// <summary>"Repositório Git" tab: branch tree (select = show its history, double click = check out, context menu), history and commit files.</summary>
public partial class GitRepositoryView : UserControl
{
    public GitRepositoryView()
    {
        InitializeComponent();
        BranchTree.SelectionChanged += (_, _) =>
        {
            if (BranchTree.SelectedItem is GitBranchNode { IsGroup: false } node) Vm?.ShowBranchCommand.Execute(node);
        };
        BranchTree.DoubleTapped += (_, e) =>
        {
            if (NodeOf(e.Source) is { IsGroup: false } node) Vm?.CheckoutCommand.Execute(node);
        };
        BranchTree.ContextRequested += OnBranchContext;
        FilesList.DoubleTapped += (_, e) =>
        {
            if ((e.Source as Control)?.DataContext is GitCommitFileRow f) Vm?.OpenCommitFileCommand.Execute(f);
        };
        FilesList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && FilesList.SelectedItem is GitCommitFileRow f)
            {
                Vm?.OpenCommitFileCommand.Execute(f);
                e.Handled = true;
            }
        };
    }

    private GitRepositoryDocument? Vm => DataContext as GitRepositoryDocument;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is { } vm)
            vm.AskText = (title, label, value) => TopLevel.GetTopLevel(this) is Window w
                ? InputDialog.AskAsync(w, title, label, value)
                : Task.FromResult<string?>(null);
    }

    private static GitBranchNode? NodeOf(object? source) =>
        (source as Control)?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext as GitBranchNode;

    private void OnBranchContext(object? sender, ContextRequestedEventArgs e)
    {
        if (Vm is not { } vm || NodeOf(e.Source) is not { IsGroup: false } node) return;
        var items = new List<object>
        {
            new MenuItem { Header = "Fazer Check-out", Command = vm.CheckoutCommand, CommandParameter = node, IsEnabled = !node.IsCurrent },
            new MenuItem { Header = "Novo Branch a partir daqui…", Command = vm.NewBranchFromCommand, CommandParameter = node },
            new MenuItem
            {
                Header = $"Mesclar em {vm.CurrentBranch}", Command = vm.MergeIntoCommand, CommandParameter = node, IsEnabled = !node.IsCurrent,
            },
            new Separator(),
            new MenuItem { Header = "Exibir Histórico", Command = vm.ShowBranchCommand, CommandParameter = node },
        };
        if (node.IsLocal)
        {
            items.Add(new Separator());
            items.Add(new MenuItem { Header = "Excluir…", Command = vm.DeleteBranchCommand, CommandParameter = node, IsEnabled = !node.IsCurrent });
        }
        new ContextMenu { ItemsSource = items }.Open(BranchTree);
        e.Handled = true;
    }
}
