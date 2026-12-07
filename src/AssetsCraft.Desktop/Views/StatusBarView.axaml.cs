using Avalonia.Controls;
using AssetsCraft.Desktop.ViewModels;

namespace AssetsCraft.Desktop.Views;

public partial class StatusBarView : UserControl
{
    public StatusBarView()
    {
        InitializeComponent();
        // ⎇ branch ▾ (Visual Studio 2026): local branches to check out, then Novo Branch…, Gerenciar Branches, Confirmar…
        ((MenuFlyout)BranchButton.Flyout!).Opening += (_, _) => BuildBranchMenu();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is StatusBarViewModel vm)
            vm.AskText = (title, label, value) => TopLevel.GetTopLevel(this) is Window w
                ? InputDialog.AskAsync(w, title, label, value)
                : Task.FromResult<string?>(null);
    }

    private void BuildBranchMenu()
    {
        if (DataContext is not StatusBarViewModel vm) return;
        var main = TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel;
        var items = new List<object>();
        if (vm.Branches.Count == 0) items.Add(new MenuItem { Header = "Nenhum branch local", IsEnabled = false });
        foreach (var b in vm.Branches)
            items.Add(new MenuItem
            {
                Header = b,
                Command = vm.CheckoutCommand,
                CommandParameter = b,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = b == vm.Branch,
            });
        items.Add(new Separator());
        items.Add(new MenuItem { Header = "Novo Branch…", Command = vm.NewBranchCommand });
        items.Add(new MenuItem { Header = "Gerenciar Branches", Command = vm.ManageBranchesCommand });
        if (main is not null) items.Add(new MenuItem { Header = "Confirmar…", Command = main.CommitChangesCommand });
        items.Add(new Separator());
        items.Add(new MenuItem { Header = "Alterações do Git", Command = vm.ShowChangesCommand });
        items.Add(new MenuItem { Header = "Atualizar", Command = vm.RefreshGitCommand });
        ((MenuFlyout)BranchButton.Flyout!).ItemsSource = items;
    }
}
