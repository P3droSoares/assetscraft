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
        ZoomText.Text = Canvas.Zoom > 0 ? $"{Canvas.Zoom * 100:0}%" : "ajustado";

    private void OnUseSelection(object? sender, RoutedEventArgs e)
    {
        _vm?.UseMapSelectionCommand.Execute(null);
        Close();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        var current = Canvas.Zoom > 0 ? Canvas.Zoom : Canvas.EffectiveZoom;
        switch (e.Key)
        {
            case Key.Escape:
                if (_vm?.MapSelection is not null) _vm.MapSelection = null;
                else Close();
                break;
            case Key.G:
                if (_vm is not null) _vm.MapShowGrid = !_vm.MapShowGrid;
                break;
            case Key.D0 or Key.NumPad0:
                Canvas.Zoom = 0;
                break;
            case Key.OemPlus or Key.Add:
                Canvas.Zoom = MapCanvas.ZoomSteps.FirstOrDefault(z => z > current + 1e-6, MapCanvas.ZoomSteps[^1]);
                break;
            case Key.OemMinus or Key.Subtract:
                Canvas.Zoom = MapCanvas.ZoomSteps.LastOrDefault(z => z < current - 1e-6, MapCanvas.ZoomSteps[0]);
                break;
            default:
                return;
        }
        UpdateZoom();
        e.Handled = true;
    }
}
