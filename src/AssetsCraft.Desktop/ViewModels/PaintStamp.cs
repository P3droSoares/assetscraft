namespace AssetsCraft.Desktop.ViewModels;

/// <summary>One cell of a stamp: a terrain char, an exact tile (-1 = empty the cell), or both; null cells are holes.</summary>
public readonly record struct StampCell(char? Char, int? Tile)
{
    public static StampCell OfChar(char c) => new(c, null);
    public static StampCell OfTile(int t) => new(null, t);
}

/// <summary>
/// What the tile tools paint, like a stamp in Tiled: a W×H pattern of cells (a single terrain char or tile is 1×1), from
/// a rectangle of the tileset, a capture of the map (right drag) or a copy of the selection. It can be flipped and
/// rotated; holes (null) leave the map as it is. The cursor holds its center cell.
/// </summary>
public sealed class PaintStamp
{
    public int Width { get; }
    public int Height { get; }
    private readonly StampCell?[] _cells;

    public PaintStamp(int width, int height, StampCell?[] cells)
    {
        if (width < 1 || height < 1 || cells.Length != width * height) throw new ArgumentException("stamp size");
        Width = width;
        Height = height;
        _cells = cells;
    }

    public static PaintStamp Single(StampCell cell) => new(1, 1, [cell]);

    public StampCell? this[int x, int y] => x >= 0 && y >= 0 && x < Width && y < Height ? _cells[y * Width + x] : null;

    public bool IsSingle => Width == 1 && Height == 1;

    /// <summary>The cells that paint something, with their offset inside the stamp.</summary>
    public IEnumerable<(int X, int Y, StampCell Cell)> Cells()
    {
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
                if (_cells[y * Width + x] is { } c) yield return (x, y, c);
    }

    /// <summary>Top-left cell of the stamp when the cursor is on (cx, cy): the cursor holds the middle (left/top of it when even).</summary>
    public (int X, int Y) Origin(int cx, int cy) => (cx - Width / 2, cy - Height / 2);

    /// <summary>The cell the stamp puts on map cell (x, y) when it is laid as a repeating pattern from (ox, oy) (Balde, formas).</summary>
    public StampCell? PatternAt(int x, int y, int ox, int oy) =>
        this[Mod(x - ox, Width), Mod(y - oy, Height)];

    /// <summary>A random cell of the stamp (modo aleatório); null when it has none.</summary>
    public StampCell? Random(Random rng)
    {
        var all = _cells.Where(c => c is not null).ToList();
        return all.Count == 0 ? null : all[rng.Next(all.Count)];
    }

    public PaintStamp FlipHorizontal() => Map(Width, Height, (x, y) => this[Width - 1 - x, y]);
    public PaintStamp FlipVertical() => Map(Width, Height, (x, y) => this[x, Height - 1 - y]);
    /// <summary>90° clockwise: the left column becomes the top row.</summary>
    public PaintStamp RotateRight() => Map(Height, Width, (x, y) => this[y, Height - 1 - x]);
    public PaintStamp RotateLeft() => Map(Height, Width, (x, y) => this[Width - 1 - y, x]);

    private static PaintStamp Map(int w, int h, Func<int, int, StampCell?> at)
    {
        var cells = new StampCell?[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                cells[y * w + x] = at(x, y);
        return new PaintStamp(w, h, cells);
    }

    private static int Mod(int a, int n) => (a % n + n) % n;
}
