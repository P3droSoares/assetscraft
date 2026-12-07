using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using AssetsCraft.Desktop.ViewModels;

namespace AssetsCraft.Desktop.Views;

/// <summary>One row of the commit graph (Histórico Local): lane lines in and out, and the commit dot.</summary>
public sealed class GitGraphCell : Control
{
    public static readonly StyledProperty<GitGraphRow?> RowProperty =
        AvaloniaProperty.Register<GitGraphCell, GitGraphRow?>(nameof(Row));

    public GitGraphRow? Row
    {
        get => GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    public const double LaneWidth = 12;

    private static readonly IBrush[] Colors =
    [
        new SolidColorBrush(Color.Parse("#0071E3")),
        new SolidColorBrush(Color.Parse("#5E5CE6")),
        new SolidColorBrush(Color.Parse("#C77C02")),
        new SolidColorBrush(Color.Parse("#AF52DE")),
        new SolidColorBrush(Color.Parse("#248A3D")),
        new SolidColorBrush(Color.Parse("#D70015")),
    ];

    static GitGraphCell()
    {
        AffectsRender<GitGraphCell>(RowProperty);
    }

    private static double X(int lane) => 2 + lane * LaneWidth + LaneWidth / 2;
    private static Pen PenFor(int lane) => new(Colors[lane % Colors.Length], 1.6);

    public override void Render(DrawingContext ctx)
    {
        if (Row is not { } row) return;
        var h = Bounds.Height;
        var mid = h / 2;
        var dot = X(row.Lane);

        // lanes coming in from above
        for (var i = 0; i < row.Before.Length; i++)
        {
            var hash = row.Before[i];
            if (hash is null) continue;
            if (hash == row.Hash)
            {
                // this lane (or a branch that forked here) ends at the dot
                ctx.DrawLine(PenFor(i), new Point(X(i), 0), new Point(dot, mid));
                continue;
            }
            ctx.DrawLine(PenFor(i), new Point(X(i), 0), new Point(X(i), mid));
            var j = Array.IndexOf(row.After, hash);
            if (j >= 0) ctx.DrawLine(PenFor(j), new Point(X(i), mid), new Point(X(j), h));
        }

        // lanes going down from the dot to its parents
        for (var j = 0; j < row.After.Length; j++)
        {
            var hash = row.After[j];
            if (hash is null || !row.Parents.Contains(hash)) continue;
            ctx.DrawLine(PenFor(j), new Point(dot, mid), new Point(X(j), h));
        }

        var color = Colors[row.Lane % Colors.Length];
        var radius = row.Parents.Count > 1 ? 4.0 : 3.5;
        ctx.DrawEllipse(row.Parents.Count > 1 ? new SolidColorBrush(Color.Parse("#FFFFFF")) : color, new Pen(color, 1.6),
            new Point(dot, mid), radius, radius);
    }
}
