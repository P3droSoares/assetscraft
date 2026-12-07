using System.Text.Json;

namespace AssetsCraft.Core.Maps;

/// <param name="Rows">One char per tile, as written in the map source.</param>
/// <param name="Data">Tile index per cell (row-major), -1 = empty.</param>
/// <param name="Raw">Tile indices straight from an imported map (Tiled/CSV): no chars to paint, only exact tiles.</param>
public sealed record MapLayer(string Name, bool Visible, string ImagePath, IReadOnlyList<string> Rows, int[] Data, bool Raw = false);

/// <param name="Layer">Null = global legend; otherwise the layer that overrides it.</param>
/// <param name="Kind">tile | random | auto | empty.</param>
public sealed record MapLegendEntry(string Char, string? Layer, string Kind, IReadOnlyList<int> Tiles);

/// <param name="Dest">Destination relative to the game's Content folder, as chosen by Claude (null = app default).</param>
public sealed record MapExport(string FullPath, string Name, string? Dest, string Format);

/// <summary>
/// A map version rendered by tools/map.mjs: out/&lt;name&gt;-vN.png (whole map) + out/&lt;name&gt;-vN.json, whose
/// meta.assetscraft.map holds the size, the tileset, every layer (image + chars + tile indices) and the exported files.
/// </summary>
public sealed class MapDocument
{
    public required string ImagePath { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int TileWidth { get; init; }
    public int TileHeight { get; init; }
    public required string TilesetPath { get; init; }
    public int TilesetColumns { get; init; }
    public int TileCount { get; init; }
    public IReadOnlyDictionary<int, string> TileNames { get; init; } = new Dictionary<int, string>();
    public IReadOnlyList<MapLayer> Layers { get; init; } = [];
    public IReadOnlyList<MapLegendEntry> Legend { get; init; } = [];
    public IReadOnlyList<MapExport> Exports { get; init; } = [];
    public string? Source { get; init; }

    public int PixelWidth => Width * TileWidth;
    public int PixelHeight => Height * TileHeight;

    /// <summary>"40×30 tiles de 16×16 · 640×480 px".</summary>
    public string Summary => $"{Width}×{Height} tiles de {TileWidth}×{TileHeight} · {PixelWidth}×{PixelHeight} px";

    public bool IsInside(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;

    public int TileAt(MapLayer layer, int x, int y) => IsInside(x, y) ? layer.Data[y * Width + x] : -1;

    public char CharAt(MapLayer layer, int x, int y) =>
        IsInside(x, y) && y < layer.Rows.Count && x < layer.Rows[y].Length ? layer.Rows[y][x] : ' ';

    /// <summary>Topmost visible layer with a tile at (x, y).</summary>
    public MapLayer? TopLayerAt(int x, int y, Func<MapLayer, bool>? visible = null)
    {
        for (var i = Layers.Count - 1; i >= 0; i--)
        {
            var l = Layers[i];
            if ((visible?.Invoke(l) ?? l.Visible) && TileAt(l, x, y) >= 0) return l;
        }
        return null;
    }

    /// <summary>How many cells use the tile, over all layers.</summary>
    public int CountOf(int tile) => tile < 0 ? 0 : Layers.Sum(l => l.Data.Count(t => t == tile));

    /// <summary>Legend chars that may produce the tile ("." in chao, "~" auto…).</summary>
    public IEnumerable<MapLegendEntry> LegendFor(int tile) => Legend.Where(e => e.Tiles.Contains(tile));

    public string TileName(int tile) => TileNames.TryGetValue(tile, out var n) ? n : "";

    /// <summary>Region of the tileset image holding the tile.</summary>
    public (int X, int Y) TileOrigin(int tile) =>
        TilesetColumns <= 0 ? (0, 0) : (tile % TilesetColumns * TileWidth, tile / TilesetColumns * TileHeight);

    /// <summary>Reads the map metadata next to a version PNG. Null when it is not a map (or unreadable).</summary>
    public static MapDocument? TryLoad(string imagePath)
    {
        try
        {
            var metaPath = Path.ChangeExtension(imagePath, ".json");
            if (!File.Exists(metaPath)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(metaPath));
            if (!doc.RootElement.TryGetProperty("meta", out var meta) ||
                !meta.TryGetProperty("assetscraft", out var ac) ||
                !ac.TryGetProperty("map", out var map)) return null;
            var outDir = Path.GetDirectoryName(imagePath)!;
            string Full(string rel) => Path.GetFullPath(Path.Combine(outDir, rel));
            int Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : 0;
            string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

            var names = new Dictionary<int, string>();
            if (map.TryGetProperty("tileNames", out var tn) && tn.ValueKind == JsonValueKind.Object)
                foreach (var p in tn.EnumerateObject())
                    if (int.TryParse(p.Name, out var i) && p.Value.ValueKind == JsonValueKind.String) names[i] = p.Value.GetString()!;

            var layers = new List<MapLayer>();
            if (map.TryGetProperty("layers", out var ls))
                foreach (var l in ls.EnumerateArray())
                {
                    var rows = l.TryGetProperty("rows", out var r) ? r.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : [];
                    var data = l.TryGetProperty("data", out var d) ? d.EnumerateArray().Select(x => x.GetInt32()).ToArray() : [];
                    layers.Add(new MapLayer(Str(l, "name") ?? $"camada{layers.Count}",
                        !l.TryGetProperty("visible", out var vis) || vis.ValueKind != JsonValueKind.False,
                        Full(Str(l, "image") ?? ""), rows, data,
                        l.TryGetProperty("raw", out var raw) && raw.ValueKind == JsonValueKind.True));
                }

            var legend = new List<MapLegendEntry>();
            if (map.TryGetProperty("legend", out var lg))
                foreach (var e in lg.EnumerateArray())
                    legend.Add(new MapLegendEntry(Str(e, "char") ?? "?", Str(e, "layer"), Str(e, "kind") ?? "tile",
                        e.TryGetProperty("tiles", out var t) ? t.EnumerateArray().Select(x => x.GetInt32()).ToList() : []));

            var exports = new List<MapExport>();
            if (map.TryGetProperty("exports", out var ex))
                foreach (var e in ex.EnumerateArray())
                {
                    var file = Str(e, "file");
                    if (file is null) continue;
                    exports.Add(new MapExport(Full(file), Str(e, "name") ?? Path.GetFileName(file), Str(e, "dest"), Str(e, "format") ?? ""));
                }

            var w = Int(map, "width");
            var h = Int(map, "height");
            // a layer whose data does not match the size would crash lookups: drop it
            layers.RemoveAll(l => l.Data.Length != w * h);
            return new MapDocument
            {
                ImagePath = imagePath,
                Width = w,
                Height = h,
                TileWidth = Math.Max(1, Int(map, "tileWidth")),
                TileHeight = Math.Max(1, Int(map, "tileHeight")),
                TilesetPath = Full(Str(map, "tileset") ?? ""),
                TilesetColumns = Int(map, "tilesetColumns"),
                TileCount = Int(map, "tileCount"),
                TileNames = names,
                Layers = layers,
                Legend = legend,
                Exports = exports,
                Source = Str(ac, "source"),
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Every file one map render produced besides the PNG and its JSON: layer images and tileset (out/map/),
    /// exported game files (out/export/&lt;stem&gt;/), the tileset preview and the source snapshot.
    /// </summary>
    public static IEnumerable<string> ByproductsOf(string imagePath)
    {
        var dir = Path.GetDirectoryName(imagePath)!;
        var stem = Path.GetFileNameWithoutExtension(imagePath);
        var mapDir = Path.Combine(dir, "map");
        if (Directory.Exists(mapDir))
            foreach (var f in Directory.EnumerateFiles(mapDir, stem + "-*.png"))
            {
                var rest = Path.GetFileNameWithoutExtension(f)[stem.Length..];
                if (rest == "-tileset" || rest.StartsWith("-layer-", StringComparison.Ordinal)) yield return f;
            }
        var exportDir = Path.Combine(dir, "export", stem);
        if (Directory.Exists(exportDir))
            foreach (var f in Directory.EnumerateFiles(exportDir, "*", SearchOption.AllDirectories)) yield return f;
        yield return Path.Combine(dir, ".preview", stem + "-tileset.png");
        yield return Path.Combine(dir, ".preview", stem + "-area.png");
        yield return Path.Combine(dir, ".sources", stem + ".map.json");
    }
}

/// <summary>A rectangle of cells on a map, in tiles (x, y from the top-left corner).</summary>
public readonly record struct MapArea(int X, int Y, int W, int H)
{
    public bool IsCell => W == 1 && H == 1;
    public int Right => X + W - 1;
    public int Bottom => Y + H - 1;

    public static MapArea Between(int x0, int y0, int x1, int y1) =>
        new(Math.Min(x0, x1), Math.Min(y0, y1), Math.Abs(x1 - x0) + 1, Math.Abs(y1 - y0) + 1);

    public MapArea ClampTo(int width, int height)
    {
        var x = Math.Clamp(X, 0, Math.Max(0, width - 1));
        var y = Math.Clamp(Y, 0, Math.Max(0, height - 1));
        return new MapArea(x, y, Math.Clamp(Right, x, width - 1) - x + 1, Math.Clamp(Bottom, y, height - 1) - y + 1);
    }
}
