using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AssetsCraft.Desktop.ViewModels;

namespace AssetsCraft.Desktop.Views;

public partial class FileExplorerView : UserControl
{
    private FileExplorerViewModel? _vm;

    public FileExplorerView() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _vm = DataContext as FileExplorerViewModel;
        if (_vm is null) return;
        _vm.SetClipboard = async text =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb) await cb.SetTextAsync(text);
        };
        _vm.AskName = (title, label, value) =>
            TopLevel.GetTopLevel(this) is Window w ? InputDialog.AskAsync(w, title, label, value) : Task.FromResult<string?>(null);
    }

    private static FileNode? NodeOf(object? source) =>
        (source as Control)?.GetSelfAndVisualAncestors().OfType<Control>().Select(c => c.DataContext).OfType<FileNode>().FirstOrDefault();

    /// <summary>Right click selects the row first, so the context menu acts on it.</summary>
    private void OnTreePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null || !e.GetCurrentPoint(this).Properties.IsRightButtonPressed) return;
        if (NodeOf(e.Source) is { IsPlaceholder: false } node) _vm.SelectedNode = node;
    }

    private void OnTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        // folders already expand/collapse on double click (TreeViewItem); files open in a tab
        if (_vm is null || NodeOf(e.Source) is not { IsDirectory: false, IsPlaceholder: false } node) return;
        _vm.Open(node);
        e.Handled = true;
    }

    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm?.SelectedNode is not { } node) return;
        switch (e.Key)
        {
            case Key.Enter:
                _vm.Open(node);
                e.Handled = true;
                break;
            case Key.F2:
                _vm.RenameCommand.Execute(node);
                e.Handled = true;
                break;
            case Key.Delete:
                _vm.DeleteCommand.Execute(node);
                e.Handled = true;
                break;
        }
    }

    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        if (e.Key == Key.Escape)
        {
            _vm.Filter = "";
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _vm.SearchResults.Count > 0)
        {
            _vm.Open(_vm.SearchResults[0]);
            e.Handled = true;
        }
        else if (e.Key == Key.Down && _vm.IsSearching)
        {
            Found.Focus();
            if (_vm.SearchResults.Count > 0) _vm.SelectedNode = _vm.SearchResults[0];
            e.Handled = true;
        }
    }
}
