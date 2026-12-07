using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using AssetsCraft.Desktop.ViewModels;

namespace AssetsCraft.Desktop.Views;

public partial class DevToolsView : UserControl
{
    private DevToolsDocument? _doc;

    public DevToolsView()
    {
        InitializeComponent();
        // agent chat in the middle, conversations on the left, build output below
        Dock.Configure("devtools", "agent");
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_doc is not null) _doc.PropertyChanged -= OnDocChanged;
        _doc = DataContext as DevToolsDocument;
        if (_doc is not null) _doc.PropertyChanged += OnDocChanged;
    }

    // the build output follows the end while it streams
    private void OnDocChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(DevToolsDocument.BuildOutput)) return;
        Dispatcher.UIThread.Post(() =>
        {
            BuildOutputBox.CaretIndex = BuildOutputBox.Text?.Length ?? 0;
        }, DispatcherPriority.Background);
    }
}
