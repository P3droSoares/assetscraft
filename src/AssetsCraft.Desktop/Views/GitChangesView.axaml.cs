using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AssetsCraft.Desktop.ViewModels;

namespace AssetsCraft.Desktop.Views;

/// <summary>"Alterações do Git" pane. Wires the clipboard / name prompt, the branch menu, double click (compare) and the row context menu.</summary>
public partial class GitChangesView : UserControl
{
    public GitChangesView()
    {
        InitializeComponent();
        ((MenuFlyout)BranchButton.Flyout!).Opening += (_, _) => BuildBranchMenu();

        foreach (var tree in new[] { StagedTree, ChangesTree })
        {
            tree.DoubleTapped += OnTreeDoubleTapped;
            tree.ContextRequested += OnTreeContextRequested;
            tree.KeyDown += OnTreeKeyDown;
        }
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) UpdateActive();
        };
    }

    private GitChangesViewModel? Vm => DataContext as GitChangesViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is { } vm)
        {
            vm.SetClipboard = text => TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text) ?? Task.CompletedTask;
            vm.AskText = (title, label, value) => TopLevel.GetTopLevel(this) is Window w
                ? InputDialog.AskAsync(w, title, label, value)
                : Task.FromResult<string?>(null);
        }
        UpdateActive();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateActive();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Vm?.SetActive(false);
    }

    private void UpdateActive() => Vm?.SetActive(this.IsAttachedToVisualTree() && IsEffectivelyVisible);

    private void OnCloseResult(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.Result = null;
    }

    // ------------------------------------------------------------------ branch menu

    private void BuildBranchMenu()
    {
        if (Vm is not { } vm) return;
        var items = new List<object>();
        foreach (var b in vm.Branches)
            items.Add(new MenuItem
            {
                Header = b,
                Command = vm.CheckoutCommand,
                CommandParameter = b,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = b == vm.Branch,
            });
        if (items.Count == 0) items.Add(new MenuItem { Header = "Nenhum branch local", IsEnabled = false });
        items.Add(new Separator());
        items.Add(new MenuItem { Header = "Novo Branch…", Command = vm.NewBranchCommand });
        items.Add(new MenuItem { Header = "Gerenciar Branches", Command = vm.ManageBranchesCommand });
        ((MenuFlyout)BranchButton.Flyout!).ItemsSource = items;
    }

    // ------------------------------------------------------------------ tree rows

    private static GitChangeNode? NodeOf(object? source) =>
        (source as Control)?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext as GitChangeNode;

    private void OnTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual v && v.FindAncestorOfType<Button>() is not null) return;
        if (NodeOf(e.Source) is { IsFile: true } node) Vm?.CompareCommand.Execute(node);
    }

    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm || (sender as TreeView)?.SelectedItem is not GitChangeNode node) return;
        switch (e.Key)
        {
            case Key.Enter when node.IsFile:
                vm.CompareCommand.Execute(node);
                e.Handled = true;
                break;
            case Key.Space:
                (node.Staged ? vm.UnstageCommand : vm.StageCommand).Execute(node);
                e.Handled = true;
                break;
        }
    }

    private void OnTreeContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (Vm is not { } vm || sender is not TreeView tree || NodeOf(e.Source) is not { } node) return;
        tree.SelectedItem = node;
        var items = new List<object>();
        if (node.IsFile)
        {
            items.Add(new MenuItem { Header = "Abrir", Command = vm.OpenCommand, CommandParameter = node });
            items.Add(new MenuItem { Header = "Comparar com Não Modificado", Command = vm.CompareCommand, CommandParameter = node, InputGesture = new KeyGesture(Key.Enter) });
            items.Add(new MenuItem { Header = "Exibir Histórico", Command = vm.ShowHistoryCommand, CommandParameter = node });
            items.Add(new Separator());
        }
        items.Add(node.Staged
            ? new MenuItem { Header = "Cancelar Preparo", Command = vm.UnstageCommand, CommandParameter = node }
            : new MenuItem { Header = "Preparar", Command = vm.StageCommand, CommandParameter = node });
        if (!node.Staged)
            items.Add(new MenuItem { Header = "Desfazer Alterações…", Command = vm.UndoCommand, CommandParameter = node });
        items.Add(new Separator());
        items.Add(new MenuItem { Header = "Copiar caminho", Command = vm.CopyPathCommand, CommandParameter = node });
        var menu = new ContextMenu { ItemsSource = items };
        menu.Open(tree);
        e.Handled = true;
    }
}
