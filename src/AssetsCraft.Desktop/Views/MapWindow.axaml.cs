using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using AssetsCraft.Desktop.ViewModels;

namespace AssetsCraft.Desktop.Views;

/// <summary>The map in a big window: same layers, selection and highlight as the side panel, its own zoom.</summary>
public partial class MapWindow : Window
{
    private readonly ProjectViewModel? _vm;

    public MapWindow() => InitializeComponent();

    public MapWindow(ProjectViewModel vm, string name) : this()
    {
        _vm = vm;
        DataContext = vm;
        Title = $"Mapa · {name}";
        TitleText.Text = name;
        Canvas.PropertyChanged += (_, e) =>
        {
            if (e.Property == MapCanvas.ZoomProperty || e.Property == MapCanvas.DocumentProperty) UpdateZoom();
        };
        // the studio opens in the main window: this one closes first
        Canvas.CellMenuRequested += (canvas, x, y, at) => MapCellMenu.Show(canvas, vm, x, y, at, Close);
        Opened += (_, _) =>
        {
            Canvas.Focus();
            UpdateZoom();
        };
    }

    private void UpdateZoom() =>
        ZoomText.Text = Canvas.Zoom > 0 ? ProjectViewModel.ZoomLabel(Canvas.Zoom) : "ajustado";

    private void OnUseSelection(object? sender, RoutedEventArgs e)
    {
        _vm?.UseMapSelectionCommand.Execute(null);
        Close();
    }

    /// <summary>The map keys (tools, zoom, grid) are the canvas's; Ctrl+S saves; Esc that nothing else wanted closes the window.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        if (e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control && _vm is not null)
        {
            _vm.SaveMapCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Escape) return;
        Close();
        e.Handled = true;
    }
}
