using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using AssetsCraft.Desktop.ViewModels;

namespace AssetsCraft.Desktop.Views;

public partial class GitDiffView : UserControl
{
    private GitDiffDocument? _doc;

    public GitDiffView() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_doc is not null) _doc.ScrollRequested -= OnScrollRequested;
        _doc = DataContext as GitDiffDocument;
        if (_doc is not null) _doc.ScrollRequested += OnScrollRequested;
    }

    private void OnScrollRequested(int index) => Dispatcher.UIThread.Post(() =>
    {
        var list = _doc?.IsInline == true ? InlineList : SideList;
        if (index < 0 || index >= list.ItemCount) return;
        // a few rows of context above the change, like Visual Studio
        list.ScrollIntoView(Math.Min(list.ItemCount - 1, index + 8));
        list.ScrollIntoView(Math.Max(0, index - 3));
        list.SelectedIndex = index;
    });

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_doc is null || !e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
        if (e.Key == Key.Down) { _doc.NextChangeCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Up) { _doc.PreviousChangeCommand.Execute(null); e.Handled = true; }
    }
}
