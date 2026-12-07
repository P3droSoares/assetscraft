using System.Text.Json;
using System.Text.Json.Nodes;

namespace AssetsCraft.Core.Maps;

/// <summary>A free collision box, in world pixels (map top-left = 0,0).</summary>
public readonly record struct CollisionBox(int X, int Y, int W, int H)
{
    public int Right => X + W;
    public int Bottom => Y + H;
    public bool Contains(double px, double py) => px >= X && py >= Y && px < Right && py < Bottom;

    public static CollisionBox Between(int x0, int y0, int x1, int y1) =>
        new(Math.Min(x0, x1), Math.Min(y0, y1), Math.Abs(x1 - x0), Math.Abs(y1 - y0));
}

/// <summary>
/// The game's collision for one map, as the collision editor sees it: the ground rule (cells of the
/// <see cref="Layer"/> whose char is one of <see cref="SolidChars"/> are walls), cells forced solid or free on top
/// of it, and free boxes in pixels (buildings and props baked into the ground PNGs). Saved next to the game's map
/// file as &lt;map&gt;.collision.json, which the game reads on load.
/// </summary>
public sealed class CollisionMap
{
    public const string DefaultSolidChars = "^~_";

    public string Layer { get; set; } = "chao";
    public string SolidChars { get; set; } = DefaultSolidChars;
    public HashSet<(int X, int Y)> Add { get; private set; } = [];
    public HashSet<(int X, int Y)> Remove { get; private set; } = [];
    public List<CollisionBox> Boxes { get; private set; } = [];

    /// <summary>Cells made a diagonal half block (2 ◣, 3 ◢, 4 ◤, 5 ◥), whatever the map says there.</summary>
    public Dictionary<(int X, int Y), byte> Slopes { get; private set; } = [];

    /// <summary>
    /// The map's generated collision layer (&lt;map&gt;.colisao.csv, e.g. the ravine walls the map rules compute):
    /// per cell 0 free, 1 full, 2 ◣, 3 ◢, 4 ◤, 5 ◥ (half block cut on the diagonal). Read-only here; hand edits go
    /// in <see cref="Add"/>/<see cref="Remove"/>. Null = the map has none.
    /// </summary>
    public byte[,]? Shapes { get; set; }

    /// <summary>Where <see cref="Shapes"/> came from (the game reads the same file).</summary>
    public string? ShapesPath { get; set; }

    public int ShapeAt(int x, int y) =>
        Shapes is { } s && x >= 0 && y >= 0 && x < s.GetLength(0) && y < s.GetLength(1) ? s[x, y] : 0;

    /// <summary>
    /// Collision by the map alone, before hand edits: 0 free, 1 full wall (ground char or a full cell of the
    /// collision layer), 2-5 a diagonal half block of the collision layer.
    /// </summary>
    public int BaseShape(MapDocument doc, int x, int y)
    {
        if (!doc.IsInside(x, y)) return 1;
        var layer = doc.Layers.FirstOrDefault(l => l.Name == Layer);
        if (layer is not null && SolidChars.Contains(doc.CharAt(layer, x, y))) return 1;
        var shape = ShapeAt(x, y);
        return shape is >= 1 and <= 5 ? shape : 0;
    }

    /// <summary>
    /// What the game ends up with: 0 free, 1 full, 2-5 diagonal (hand "add" makes a cell full, "remove" frees it).
    /// </summary>
    public int ShapeOf(MapDocument doc, int x, int y) =>
        Slopes.TryGetValue((x, y), out var k) ? k : Add.Contains((x, y)) ? 1 : Remove.Contains((x, y)) ? 0 : BaseShape(doc, x, y);

    /// <summary>Wall (or half wall) by the map alone (outside the map counts as a wall in the game too).</summary>
    public bool IsBaseSolid(MapDocument doc, int x, int y) => BaseShape(doc, x, y) != 0;

    public bool IsSolid(MapDocument doc, int x, int y) => ShapeOf(doc, x, y) != 0;

    /// <summary>Makes the cell a full wall / free, storing only what differs from the map (a diagonal becomes full).</summary>
    public bool SetSolid(MapDocument doc, int x, int y, bool solid)
    {
        if (!doc.IsInside(x, y) || ShapeOf(doc, x, y) == (solid ? 1 : 0)) return false;
        var baseShape = BaseShape(doc, x, y);
        Slopes.Remove((x, y));
        Add.Remove((x, y));
        Remove.Remove((x, y));
        if (solid && baseShape != 1) Add.Add((x, y));
        if (!solid && baseShape != 0) Remove.Add((x, y));
        return true;
    }

    /// <summary>Makes the cell a diagonal half block (2 ◣, 3 ◢, 4 ◤, 5 ◥).</summary>
    public bool SetSlope(MapDocument doc, int x, int y, int shape)
    {
        if (!doc.IsInside(x, y) || shape is < 2 or > 5 || ShapeOf(doc, x, y) == shape) return false;
        Add.Remove((x, y));
        Remove.Remove((x, y));
        if (BaseShape(doc, x, y) == shape) Slopes.Remove((x, y));
        else Slopes[(x, y)] = (byte)shape;
        return true;
    }

    /// <summary>Back to what the ground rule says.</summary>
    public bool Reset(int x, int y) => Add.Remove((x, y)) | Remove.Remove((x, y)) | Slopes.Remove((x, y));

    public int CountSolid(MapDocument doc)
    {
        var n = 0;
        for (var y = 0; y < doc.Height; y++)
            for (var x = 0; x < doc.Width; x++)
                if (IsSolid(doc, x, y)) n++;
        return n;
    }

    public CollisionMap Clone() => new()
    {
        Layer = Layer,
        SolidChars = SolidChars,
        Add = [.. Add],
        Remove = [.. Remove],
        Boxes = [.. Boxes],
        Slopes = new(Slopes),
        Shapes = Shapes,
        ShapesPath = ShapesPath,
        FileSize = FileSize,
    };

    /// <summary>Map size written in the file (null = not in the file or not read from one).</summary>
    public (int W, int H)? FileSize { get; private set; }

    /// <summary>
    /// Brings the hand edits back in line with the map, in place, and says what changed (empty = nothing stale):
    /// a layer the map no longer has, a ground rule missing one of the map's wall chars (^ ~ _ — the editor never
    /// removes them, so that is an old file), cells outside the map, "add" on cells the map already walls,
    /// "remove" on cells the map already leaves free, boxes outside the map, and a size from an older map.
    /// </summary>
    public List<string> Tidy(MapDocument doc)
    {
        var changes = new List<string>();
        if (doc.Layers.Count > 0 && doc.Layers.All(l => l.Name != Layer))
        {
            var layer = doc.Layers.FirstOrDefault(l => l.Name is "chao" or "ground" or "terreno")?.Name ?? doc.Layers[0].Name;
            changes.Add($"camada “{Layer}” não existe mais no mapa: agora é “{layer}”");
            Layer = layer;
        }
        if (doc.Layers.FirstOrDefault(l => l.Name == Layer) is { } ground)
        {
            var present = new HashSet<char>(ground.Rows.SelectMany(r => r));
            var missing = DefaultSolidChars.Where(c => present.Contains(c) && !SolidChars.Contains(c)).ToList();
            if (missing.Count > 0)
            {
                SolidChars += new string([.. missing]);
                changes.Add($"regra do chão voltou a contar {string.Join(" ", missing)} como parede");
            }
        }
        var addStale = Add.Where(c => !doc.IsInside(c.X, c.Y) || BaseShape(doc, c.X, c.Y) == 1).ToList();
        foreach (var c in addStale) Add.Remove(c);
        if (addStale.Count > 0) changes.Add($"{addStale.Count} bloqueio(s) à mão que o mapa já faz");
        var removeStale = Remove.Where(c => !doc.IsInside(c.X, c.Y) || BaseShape(doc, c.X, c.Y) == 0).ToList();
        foreach (var c in removeStale) Remove.Remove(c);
        var slopeStale = Slopes.Where(c => !doc.IsInside(c.Key.X, c.Key.Y) || BaseShape(doc, c.Key.X, c.Key.Y) == c.Value).Select(c => c.Key).ToList();
        foreach (var c in slopeStale) Slopes.Remove(c);
        if (slopeStale.Count > 0) changes.Add($"{slopeStale.Count} diagonal(is) que o mapa já faz");
        if (removeStale.Count > 0) changes.Add($"{removeStale.Count} liberação(ões) à mão em células que o mapa já deixa livres");
        int pw = doc.Width * doc.TileWidth, ph = doc.Height * doc.TileHeight;
        var boxesOut = Boxes.Where(b => b.Right <= 0 || b.Bottom <= 0 || b.X >= pw || b.Y >= ph).ToList();
        foreach (var b in boxesOut) Boxes.Remove(b);
        if (boxesOut.Count > 0) changes.Add($"{boxesOut.Count} caixa(s) fora do mapa");
        if (FileSize is { } size && (size.W != doc.Width || size.H != doc.Height))
        {
            changes.Add($"tamanho do mapa mudou ({size.W}×{size.H} → {doc.Width}×{doc.Height})");
            FileSize = (doc.Width, doc.Height);
        }
        return changes;
    }

    /// <summary>
    /// Deletes the collision file and the copies the game's build put in its output folders (bin/…): the build
    /// copies it with PreserveNewest, which never deletes, so a stale copy would keep overriding the map.
    /// Returns how many files were deleted.
    /// </summary>
    public static int DeleteWithBuildCopies(string path, string contentRoot)
    {
        var n = 0;
        if (File.Exists(path)) { File.Delete(path); n++; }
        var rel = Path.GetRelativePath(contentRoot, path);
        var contentName = Path.GetFileName(Path.TrimEndingDirectorySeparator(contentRoot));
        var projectDir = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(contentRoot));
        if (projectDir is null || rel.StartsWith("..")) return n;
        foreach (var output in new[] { "bin", "obj" })
        {
            var root = Path.Combine(projectDir, output);
            if (!Directory.Exists(root)) continue;
            foreach (var copy in Directory.EnumerateFiles(root, Path.GetFileName(path), SearchOption.AllDirectories))
            {
                // only …/<Content>/<same relative path>
                var copyRel = Path.Combine(contentName, rel);
                if (!copy.Replace('\\', '/').EndsWith("/" + copyRel.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)) continue;
                try { File.Delete(copy); n++; } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        return n;
    }

    public bool SameAs(CollisionMap other) =>
        Layer == other.Layer && SolidChars == other.SolidChars && Add.SetEquals(other.Add) && Remove.SetEquals(other.Remove)
        && Boxes.SequenceEqual(other.Boxes)
        && Slopes.Count == other.Slopes.Count && Slopes.All(kv => other.Slopes.TryGetValue(kv.Key, out var v) && v == kv.Value);

    // ------------------------------------------------------------------ file

    /// <summary>
    /// Where the game finds it: next to the map's text file in Content (e.g. Content/maps/capitulo1.collision.json),
    /// or Content/maps/&lt;name&gt;.collision.json when the map has no text export.
    /// </summary>
    public static string PathFor(string contentRoot, MapDocument doc, string fallbackName)
    {
        var text = doc.Exports.FirstOrDefault(e => e.Format is "txt" or "text" or "sections" || e.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
        if (text is not null)
        {
            var rel = text.Dest ?? Path.Combine("maps", text.Name);
            var dir = Path.GetDirectoryName(rel) ?? "maps";
            return Path.GetFullPath(Path.Combine(contentRoot, dir, Path.GetFileNameWithoutExtension(rel) + ".collision.json"));
        }
        var safe = string.Concat(fallbackName.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? char.ToLowerInvariant(c) : '-'));
        return Path.Combine(contentRoot, "maps", safe + ".collision.json");
    }

    /// <summary>
    /// The generated collision layer next to the map: the CSV export of a "colis…" layer, else
    /// &lt;map&gt;.colisao.csv beside the collision file (the name the game looks for).
    /// </summary>
    public static string ShapesPathFor(string contentRoot, MapDocument doc, string collisionPath)
    {
        var csv = doc.Exports.FirstOrDefault(e => e.Format == "csv" && e.Name.Contains("colis", StringComparison.OrdinalIgnoreCase));
        if (csv?.Dest is { Length: > 0 } dest) return Path.GetFullPath(Path.Combine(contentRoot, dest));
        var name = Path.GetFileName(collisionPath);
        name = name.EndsWith(".collision.json", StringComparison.OrdinalIgnoreCase) ? name[..^".collision.json".Length] : Path.GetFileNameWithoutExtension(name);
        return Path.Combine(Path.GetDirectoryName(collisionPath) ?? contentRoot, name + ".colisao.csv");
    }

    /// <summary>Reads a collision layer CSV (one row per map row, one int per cell); null when missing.</summary>
    public static byte[,]? LoadShapes(string path, int width, int height)
    {
        if (!File.Exists(path) || width <= 0 || height <= 0) return null;
        var shapes = new byte[width, height];
        var y = 0;
        foreach (var line in File.ReadLines(path))
        {
            if (y >= height) break;
            if (line.Length == 0) continue;
            var x = 0;
            foreach (var part in line.Split(','))
            {
                if (x >= width) break;
                if (int.TryParse(part, out var v) && v is >= 1 and <= 5) shapes[x, y] = (byte)v;
                x++;
            }
            y++;
        }
        return shapes;
    }

    public static CollisionMap Load(string path)
    {
        var map = new CollisionMap();
        if (!File.Exists(path)) return map;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = doc.RootElement;
        if (root.TryGetProperty("layer", out var l) && l.GetString() is { Length: > 0 } layer) map.Layer = layer;
        if (root.TryGetProperty("solidChars", out var s) && s.GetString() is { } chars) map.SolidChars = chars;
        if (root.TryGetProperty("width", out var w) && w.ValueKind == JsonValueKind.Number
            && root.TryGetProperty("height", out var h) && h.ValueKind == JsonValueKind.Number)
            map.FileSize = (w.GetInt32(), h.GetInt32());
        foreach (var (name, set) in new[] { ("add", map.Add), ("remove", map.Remove) })
            if (root.TryGetProperty(name, out var cells) && cells.ValueKind == JsonValueKind.Array)
                foreach (var c in cells.EnumerateArray())
                    if (c.GetArrayLength() >= 2) set.Add((c[0].GetInt32(), c[1].GetInt32()));
        if (root.TryGetProperty("boxes", out var boxes) && boxes.ValueKind == JsonValueKind.Array)
            foreach (var b in boxes.EnumerateArray())
                if (b.GetArrayLength() >= 4 && b[2].GetInt32() > 0 && b[3].GetInt32() > 0)
                    map.Boxes.Add(new CollisionBox(b[0].GetInt32(), b[1].GetInt32(), b[2].GetInt32(), b[3].GetInt32()));
        if (root.TryGetProperty("slopes", out var slopes) && slopes.ValueKind == JsonValueKind.Array)
            foreach (var c in slopes.EnumerateArray())
                if (c.GetArrayLength() >= 3 && c[2].GetInt32() is >= 2 and <= 5)
                    map.Slopes[(c[0].GetInt32(), c[1].GetInt32())] = (byte)c[2].GetInt32();
        return map;
    }

    public void Save(string path, MapDocument doc)
    {
        static JsonArray Cells(IEnumerable<(int X, int Y)> set) =>
            new(set.OrderBy(c => c.Y).ThenBy(c => c.X).Select(c => (JsonNode)new JsonArray(c.X, c.Y)).ToArray());
        var json = new JsonObject
        {
            ["version"] = 1,
            ["comment"] = "Tecelume: colisao do mapa. Parede = celula da camada 'layer' com char em 'solidChars' "
                          + "ou celula do <mapa>.colisao.csv (1 cheio, 2-5 meio bloco na diagonal), mais 'add' (tiles x,y bloqueados), "
                          + "menos 'remove' (tiles liberados); 'slopes' = tiles x,y,k de meio bloco na diagonal (2 ◣, 3 ◢, 4 ◤, 5 ◥); "
                          + "'boxes' = caixas x,y,w,h em pixels do mundo.",
            ["tileWidth"] = doc.TileWidth,
            ["tileHeight"] = doc.TileHeight,
            ["width"] = doc.Width,
            ["height"] = doc.Height,
            ["layer"] = Layer,
            ["solidChars"] = SolidChars,
            ["add"] = Cells(Add),
            ["remove"] = Cells(Remove),
            ["slopes"] = new JsonArray(Slopes.OrderBy(c => c.Key.Y).ThenBy(c => c.Key.X)
                .Select(c => (JsonNode)new JsonArray(c.Key.X, c.Key.Y, (int)c.Value)).ToArray()),
            ["boxes"] = new JsonArray(Boxes.Select(b => (JsonNode)new JsonArray(b.X, b.Y, b.W, b.H)).ToArray()),
        };
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, json.ToJsonString(new JsonSerializerOptions { WriteIndented = false }) + "\n");
        File.Move(tmp, path, overwrite: true);
        FileSize = (doc.Width, doc.Height);
    }
}
