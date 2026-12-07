using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using AssetsCraft.Core.Maps;

namespace AssetsCraft.Desktop.ViewModels;

/// <summary>Pieces of a rendered map cut out as PNG (for the tile studio). UI thread only.</summary>
internal static class MapImages
{
    public const int ContextRadius = 2;   // 5×5 cells around the tile
    public const int ContextZoom = 8;

    /// <summary>
    /// tile-original.png (the tile, exact size), contexto.png (the cells around it, 1:1), contexto-8x.png (the same,
    /// enlarged) and contexto.txt (which cell is the tile inside the context).
    /// </summary>
    public static Dictionary<string, byte[]> ForTileEdit(MapDocument map, int x, int y, int tile)
    {
        var files = new Dictionary<string, byte[]>();
        int tw = map.TileWidth, th = map.TileHeight;
        using (var tileset = Load(map.TilesetPath))
        {
            var (ox, oy) = map.TileOrigin(tile);
            files["tile-original.png"] = Cut(tileset, new Rect(ox, oy, tw, th), 1);
        }
        int x0 = Math.Max(0, x - ContextRadius), y0 = Math.Max(0, y - ContextRadius);
        int x1 = Math.Min(map.Width - 1, x + ContextRadius), y1 = Math.Min(map.Height - 1, y + ContextRadius);
        using (var whole = Load(map.ImagePath))
        {
            var area = new Rect(x0 * tw, y0 * th, (x1 - x0 + 1) * tw, (y1 - y0 + 1) * th);
            files["contexto.png"] = Cut(whole, area, 1);
            files["contexto-8x.png"] = Cut(whole, area, ContextZoom);
        }
        files["contexto.txt"] = System.Text.Encoding.UTF8.GetBytes(
            $"contexto.png = células x {x0}–{x1}, y {y0}–{y1} do mapa ({x1 - x0 + 1}×{y1 - y0 + 1} tiles de {tw}×{th} px).\n" +
            $"O tile editado é a célula {x},{y}: coluna {x - x0 + 1}, linha {y - y0 + 1} do contexto " +
            $"(pixels {(x - x0) * tw},{(y - y0) * th} a {(x - x0 + 1) * tw - 1},{(y - y0 + 1) * th - 1}).\n" +
            $"contexto-8x.png é o mesmo ampliado {ContextZoom}x.\n");
        return files;
    }

    private static Bitmap Load(string path)
    {
        using var ms = new MemoryStream(File.ReadAllBytes(path));
        return new Bitmap(ms);
    }

    private static byte[] Cut(Bitmap source, Rect area, int zoom)
    {
        var size = new PixelSize((int)area.Width * zoom, (int)area.Height * zoom);
        using var rtb = new RenderTargetBitmap(size);
        using (var c = rtb.CreateDrawingContext())
        using (c.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
            c.DrawImage(source, area, new Rect(0, 0, size.Width, size.Height));
        using var ms = new MemoryStream();
        rtb.Save(ms);
        return ms.ToArray();
    }
}
