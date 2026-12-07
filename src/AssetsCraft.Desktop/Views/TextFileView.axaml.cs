using Avalonia.Controls;
using Avalonia.Input;
using AssetsCraft.Desktop.ViewModels;

namespace AssetsCraft.Desktop.Views;

public partial class TextFileView : UserControl
{
    public TextFileView()
    {
        InitializeComponent();
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.CaretIndexProperty) UpdateCaret();
        };
    }

    private void UpdateCaret()
    {
        if (DataContext is not TextFileDocument doc) return;
        var text = Editor.Text ?? "";
        var i = Math.Clamp(Editor.CaretIndex, 0, text.Length);
        var lineStart = i == 0 ? 0 : text.LastIndexOf('\n', i - 1) + 1;
        doc.CaretLine = 1 + text.AsSpan(0, lineStart).Count('\n');
        doc.CaretColumn = i - lineStart + 1;
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control) && DataContext is TextFileDocument doc)
        {
            doc.Save();
            e.Handled = true;
        }
    }
}
