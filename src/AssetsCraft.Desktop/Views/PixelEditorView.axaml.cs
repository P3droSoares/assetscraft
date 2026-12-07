using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using AssetsCraft.Desktop.ViewModels;

namespace AssetsCraft.Desktop.Views;

public partial class PixelEditorView : UserControl
{
    public PixelEditorView()
    {
        InitializeComponent();
        // right click on a swatch = secondary color
        foreach (var list in new[] { PaletteList, RecentList, ImageColorList })
            list.AddHandler(PointerPressedEvent, OnSwatchPressed, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnKeys, RoutingStrategies.Tunnel);
    }

    private PixelEditorDocument? Doc => DataContext as PixelEditorDocument;

    private void OnSwatchPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsRightButtonPressed) return;
        if ((e.Source as Control)?.DataContext is PixelSwatch s && Doc is { } d)
        {
            d.PickSecondary(s);
            e.Handled = true;
        }
    }

    private void OnKeys(object? sender, KeyEventArgs e)
    {
        if (Doc is not { } d) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var typing = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox;

        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.S: d.SaveCommand.Execute(null); break;
                case Key.Z when shift: d.RedoCommand.Execute(null); break;
                case Key.Z when !typing: d.UndoCommand.Execute(null); break;
                case Key.Y when !typing: d.RedoCommand.Execute(null); break;
                case Key.A when !typing: d.SelectAllCommand.Execute(null); break;
                case Key.C when !typing: d.CopySelectionCommand.Execute(null); break;
                case Key.V when !typing: d.PasteClipboardCommand.Execute(null); break;
                default: return;
            }
            e.Handled = true;
            return;
        }
        if (typing || e.KeyModifiers != KeyModifiers.None && e.KeyModifiers != KeyModifiers.Shift) return;
        switch (e.Key)
        {
            case Key.B: d.SetToolCommand.Execute("Pencil"); break;
            case Key.E: d.SetToolCommand.Execute("Eraser"); break;
            case Key.G: d.SetToolCommand.Execute("Fill"); break;
            case Key.I: d.SetToolCommand.Execute("Picker"); break;
            case Key.U: d.SetToolCommand.Execute("Rect"); break;
            case Key.L: d.SetToolCommand.Execute("Line"); break;
            case Key.M: d.SetToolCommand.Execute("Select"); break;
            case Key.X: d.SwapColorsCommand.Execute(null); break;
            case Key.Add or Key.OemPlus: d.ZoomInCommand.Execute(null); break;
            case Key.Subtract or Key.OemMinus: d.ZoomOutCommand.Execute(null); break;
            case Key.D0 or Key.NumPad0: d.ZoomFitCommand.Execute(null); break;
            case Key.Delete: d.DeleteSelectionCommand.Execute(null); break;
            case Key.Escape: d.DeselectCommand.Execute(null); break;
            case Key.D1: d.SetBrushCommand.Execute("1"); break;
            case Key.D2: d.SetBrushCommand.Execute("2"); break;
            case Key.D3: d.SetBrushCommand.Execute("3"); break;
            case Key.D4: d.SetBrushCommand.Execute("4"); break;
            default: return;
        }
        e.Handled = true;
    }
}
