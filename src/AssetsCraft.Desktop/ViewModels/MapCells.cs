using AssetsCraft.Core.Maps;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>Cell geometry of the map tools: lines, ellipses, rectangles and cell sets ↔ selection rectangles.</summary>
public static class MapCells
{
    /// <summary>The cells of a straight line (8-connected), both ends included.</summary>
    public static List<(int X, int Y)> Line((int X, int Y) a, (int X, int Y) b)
    {
        var cells = new List<(int, int)>();
        int x = a.X, y = a.Y, dx = Math.Abs(b.X - x), dy = -Math.Abs(b.Y - y), sx = x < b.X ? 1 : -1, sy = y < b.Y ? 1 : -1, err = dx + dy;
        while (true)
        {
            cells.Add((x, y));
            if (x == b.X && y == b.Y) break;
            var e2 = 2 * err;
            if (e2 >= dy) { err += dy; x += sx; }
            if (e2 <= dx) { err += dx; y += sy; }
        }
        return cells;
    }

    /// <summary>A line where each step moves one cell sideways or up/down, never diagonally (4-connected).</summary>
    public static List<(int X, int Y)> ManhattanLine((int X, int Y) a, (int X, int Y) b)
    {
        var line = Line(a, b);
        var cells = new List<(int, int)>(line.Count * 2) { line[0] };
        for (var i = 1; i < line.Count; i++)
        {
            var (px, py) = line[i - 1];
            var (x, y) = line[i];
            if (x != px && y != py) cells.Add((x, py));
            cells.Add((x, y));
        }
        return cells;
    }

    /// <summary>
    /// Outline of the ellipse with this center and radii, by the midpoint method (each quadrant mirrored, the two
    /// regions where x or y advances fastest walked separately), so the outline is closed with no doubled cells.
    /// </summary>
    public static List<(int X, int Y)> EllipseOutline((int X, int Y) center, int rx, int ry)
    {
        var set = new HashSet<(int, int)>();
        var (cx, cy) = center;
        void Plot4(int x, int y)
        {
            set.Add((cx + x, cy + y)); set.Add((cx - x, cy + y));
            set.Add((cx + x, cy - y)); set.Add((cx - x, cy - y));
        }
        if (rx == 0 || ry == 0)
        {
            for (var y = -ry; y <= ry; y++) for (var x = -rx; x <= rx; x++) set.Add((cx + x, cy + y));
            return [.. set];
        }
        long a2 = (long)rx * rx, b2 = (long)ry * ry;
        // region 1: the slope is under 1, x steps every time
        long px = 0, py = ry;
        var d1 = b2 - a2 * ry + a2 / 4.0;
        while (b2 * px < a2 * py)
        {
            Plot4((int)px, (int)py);
            if (d1 < 0) d1 += b2 * (2 * px + 3);
            else { d1 += b2 * (2 * px + 3) + a2 * (-2 * py + 2); py--; }
            px++;
        }
        // region 2: y steps every time
        var d2 = b2 * (px + 0.5) * (px + 0.5) + a2 * (py - 1) * (py - 1) - a2 * b2;
        while (py >= 0)
        {
            Plot4((int)px, (int)py);
            if (d2 > 0) d2 += a2 * (-2 * py + 3);
            else { d2 += b2 * (2 * px + 2) + a2 * (-2 * py + 3); px++; }
            py--;
        }
        return [.. set];
    }

    /// <summary>The filled ellipse inscribed in the rectangle (cells whose center falls inside it).</summary>
    /// <summary>
    /// A round brush of <paramref name="diameter"/> cells on <paramref name="center"/> (even sizes lean up-left):
    /// 1 one cell, 2 a 2×2 block, 3 a plus, 5 and up a disk. A cell counts when its center is inside the circle,
    /// shrunk by half a cell's margin so the small sizes come out round and not square.
    /// </summary>
    public static List<(int X, int Y)> Disk((int X, int Y) center, int diameter)
    {
        var d = Math.Max(1, diameter);
        var r = d / 2.0;
        var limit = r * r - r / 2 + 1e-9;
        int ox = center.X - (d - 1) / 2, oy = center.Y - (d - 1) / 2;
        var cells = new List<(int, int)>(d * d);
        for (var j = 0; j < d; j++)
            for (var i = 0; i < d; i++)
            {
                double dx = i + 0.5 - r, dy = j + 0.5 - r;
                if (dx * dx + dy * dy <= limit) cells.Add((ox + i, oy + j));
            }
        return cells;
    }

    public static List<(int X, int Y)> EllipseFilled(MapArea r)
    {
        var cells = new List<(int, int)>();
        if (r.W <= 0 || r.H <= 0) return cells;
        double cx = r.X + r.W / 2.0, cy = r.Y + r.H / 2.0, rx = r.W / 2.0, ry = r.H / 2.0;
        for (var y = r.Y; y <= r.Bottom; y++)
            for (var x = r.X; x <= r.Right; x++)
            {
                double nx = (x + 0.5 - cx) / rx, ny = (y + 0.5 - cy) / ry;
                if (nx * nx + ny * ny <= 1.0001) cells.Add((x, y));
            }
        // very thin ellipses: no cell center inside, take the middle line
        if (cells.Count == 0)
            for (var y = r.Y; y <= r.Bottom; y++) for (var x = r.X; x <= r.Right; x++) cells.Add((x, y));
        return cells;
    }

    public static IEnumerable<(int X, int Y)> Rect(MapArea r)
    {
        for (var y = r.Y; y <= r.Bottom; y++)
            for (var x = r.X; x <= r.Right; x++)
                yield return (x, y);
    }

    /// <summary>
    /// The rectangle of a drag from <paramref name="from"/> to <paramref name="to"/>. square: the same size both ways
    /// (<paramref name="squareLarger"/>: the larger of the two, else the smaller); centered: from is the middle.
    /// </summary>
    public static MapArea DragRect((int X, int Y) from, (int X, int Y) to, bool square, bool squareLarger, bool centered)
    {
        int dx = to.X - from.X, dy = to.Y - from.Y;
        if (square)
        {
            var n = squareLarger ? Math.Max(Math.Abs(dx), Math.Abs(dy)) : Math.Min(Math.Abs(dx), Math.Abs(dy));
            dx = Math.Sign(dx == 0 ? 1 : dx) * n;
            dy = Math.Sign(dy == 0 ? 1 : dy) * n;
        }
        if (centered) return MapArea.Between(from.X - Math.Abs(dx), from.Y - Math.Abs(dy), from.X + Math.Abs(dx), from.Y + Math.Abs(dy));
        return MapArea.Between(from.X, from.Y, from.X + dx, from.Y + dy);
    }

    // ------------------------------------------------------------------ cell sets ↔ the selection (rectangles)

    public static HashSet<(int X, int Y)> FromAreas(IEnumerable<MapArea>? areas)
    {
        var set = new HashSet<(int, int)>();
        if (areas is null) return set;
        foreach (var a in areas)
            foreach (var c in Rect(a)) set.Add(c);
        return set;
    }

    /// <summary>Few rectangles covering exactly the cells: runs of each row, merged with the same run of the rows below.</summary>
    public static List<MapArea> ToAreas(IReadOnlyCollection<(int X, int Y)> cells)
    {
        var result = new List<MapArea>();
        if (cells.Count == 0) return result;
        var rows = cells.GroupBy(c => c.Y).OrderBy(g => g.Key);
        // open runs: (x0, x1) → index in result of the rectangle growing down
        var open = new Dictionary<(int, int), int>();
        var lastY = int.MinValue;
        foreach (var row in rows)
        {
            var xs = row.Select(c => c.X).OrderBy(x => x).ToList();
            var runs = new List<(int, int)>();
            var start = xs[0];
            for (var i = 1; i <= xs.Count; i++)
                if (i == xs.Count || xs[i] != xs[i - 1] + 1)
                {
                    runs.Add((start, xs[i - 1]));
                    if (i < xs.Count) start = xs[i];
                }
            var next = new Dictionary<(int, int), int>();
            foreach (var run in runs)
            {
                if (row.Key == lastY + 1 && open.TryGetValue(run, out var idx))
                {
                    var a = result[idx];
                    result[idx] = a with { H = a.H + 1 };
                    next[run] = idx;
                }
                else
                {
                    result.Add(new MapArea(run.Item1, row.Key, run.Item2 - run.Item1 + 1, 1));
                    next[run] = result.Count - 1;
                }
            }
            open = next;
            lastY = row.Key;
        }
        return result;
    }

    public static MapArea Bounds(IEnumerable<(int X, int Y)> cells)
    {
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
        foreach (var (x, y) in cells)
        {
            x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y);
        }
        return x0 > x1 ? new MapArea(0, 0, 0, 0) : MapArea.Between(x0, y0, x1, y1);
    }
}
