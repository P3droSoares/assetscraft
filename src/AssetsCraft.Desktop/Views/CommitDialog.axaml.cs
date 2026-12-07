using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AssetsCraft.Core.Git;
using AssetsCraft.Desktop.ViewModels;

namespace AssetsCraft.Desktop.Views;

/// <summary>Commit dialog (from the status bar): message, which files, Commit or Commit e Push.</summary>
public sealed partial class CommitDialogViewModel : ObservableObject
{
    private readonly GitService _git;

    public CommitDialogViewModel(string repoPath)
    {
        _git = new GitService(repoPath);
        Header = repoPath;
    }

    public string Header { get; private set; }
    public ObservableCollection<DevChangeItem> Changes { get; } = [];

    /// <summary>True once a commit went through (the dialog's result).</summary>
    public bool Committed { get; private set; }
    public Action? Done { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand))]
    private string _message = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CommitCommand))]
    private bool _isBusy;

    [ObservableProperty] private string? _result;
    [ObservableProperty] private bool _resultIsError;

    public string CountText => $"{Changes.Count(c => c.IsChecked)} de {Changes.Count} arquivo(s)";

    public bool AllChecked
    {
        get => Changes.Count > 0 && Changes.All(c => c.IsChecked);
        set
        {
            foreach (var c in Changes) c.IsChecked = value;
        }
    }

    public async Task LoadAsync()
    {
        var st = await _git.GetStatusAsync();
        if (st is null)
        {
            Result = "Esta pasta não é um repositório git.";
            ResultIsError = true;
            return;
        }
        Header = $"{st.Branch ?? "(HEAD destacado)"} · {await _git.GetRootAsync()}";
        OnPropertyChanged(nameof(Header));
        foreach (var c in st.Changes.OrderBy(c => c.Path))
        {
            var item = new DevChangeItem(c);
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(DevChangeItem.IsChecked)) return;
                OnPropertyChanged(nameof(CountText));
                OnPropertyChanged(nameof(AllChecked));
                CommitCommand.NotifyCanExecuteChanged();
            };
            Changes.Add(item);
        }
        if (Changes.Count == 0) Result = "Nada para commitar: o repositório está limpo.";
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(AllChecked));
        CommitCommand.NotifyCanExecuteChanged();
    }

    private bool CanCommit(string? push) => !IsBusy && !string.IsNullOrWhiteSpace(Message) && Changes.Any(c => c.IsChecked);

    [RelayCommand(CanExecute = nameof(CanCommit))]
    private async Task Commit(string? push)
    {
        IsBusy = true;
        ResultIsError = false;
        Result = "Fazendo commit…";
        try
        {
            var paths = Changes.Where(c => c.IsChecked).Select(c => c.Path).ToList();
            paths.AddRange(Changes.Where(c => c.IsChecked && c.Change.OriginalPath is not null).Select(c => c.Change.OriginalPath!));
            var r = await _git.CommitAsync(Message.Trim(), paths);
            if (!r.Ok)
            {
                ResultIsError = true;
                Result = "Commit falhou: " + r.Message;
                return;
            }
            Committed = true;
            if (push == "1")
            {
                Result = "Commit feito. Enviando (push)…";
                var p = await _git.PushAsync();
                if (!p.Ok)
                {
                    ResultIsError = true;
                    Result = "Commit feito, mas o push falhou: " + p.Message;
                    return;
                }
                Result = "Commit e push feitos.";
            }
            else Result = "Commit feito.";
            await Task.Delay(700);
            Done?.Invoke();
        }
        finally
        {
            IsBusy = false;
        }
    }
}

public partial class CommitDialog : Window
{
    private readonly CommitDialogViewModel? _vm;

    public CommitDialog() => InitializeComponent();

    public CommitDialog(string repoPath) : this()
    {
        _vm = new CommitDialogViewModel(repoPath) { Done = () => Close(true) };
        DataContext = _vm;
        Opened += async (_, _) =>
        {
            await _vm.LoadAsync();
            Dispatcher.UIThread.Post(() => MessageBox.Focus());
        };
    }

    /// <summary>Shows the dialog; true when something was committed.</summary>
    public static async Task<bool> ShowAsync(Window owner, string repoPath)
    {
        var d = new CommitDialog(repoPath);
        await d.ShowDialog(owner);
        return d._vm?.Committed == true;
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
