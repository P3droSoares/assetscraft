using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AssetsCraft.Core.Maps;

/// <summary>
/// Changes the app makes to a map source (maps/&lt;nome&gt;.map.json) without Claude: hand painting (Pintar) and the art
/// made in the tile studio. Every change is a plain entry of the map format (tools/map.mjs), so Claude keeps reading
/// and editing the same file: a "paint" op at the end of the layer's ops, "cellTiles" on the layer, "tileArt" on the map.
/// A copy of the file goes to maps/.historico/ before each change.
/// </summary>
public static partial class MapEditor
{
    private static readonly JsonSerializerOptions WriteOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private const int HistoryKept = 30;

    /// <summary>
    /// What hand editing stores for one cell of a layer: the char of the layer's last "paint" op and the "cellTiles"
    /// value (as JSON text: an index, a tile name, -1 or null); null = no entry (the ops/legend/rules decide).
    /// </summary>
    public readonly record struct HandEntry(string? Paint, string? Tile);

    /// <summary>The hand entries of every cell that has one, per (layer, x, y).</summary>
    public static Dictionary<(string Layer, int X, int Y), HandEntry> ReadHand(string sourceFile)
    {
        var result = new Dictionary<(string Layer, int X, int Y), HandEntry>();
        var root = Load(sourceFile);
        foreach (var layer in (root["layers"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            var name = layer["name"] is JsonValue nv && nv.TryGetValue<string>(out var n) ? n : "";
            if (LastPaint(layer) is { } paint)
                foreach (var (key, value) in paint)
                    if (Cell(key) is { } xy && value is JsonValue v && v.TryGetValue<string>(out var c))
                        result[(name, xy.X, xy.Y)] = new HandEntry(c, null);
            if (layer["cellTiles"] is JsonObject cellTiles)
                foreach (var (key, value) in cellTiles)
                    if (Cell(key) is { } xy)
                        result[(name, xy.X, xy.Y)] = result.GetValueOrDefault((name, xy.X, xy.Y)) with { Tile = value?.ToJsonString() ?? "null" };
        }
        return result;
    }

    /// <summary>
    /// Ctrl+S of the map editor: each cell's hand entries become exactly the ones given (a null part removes that entry),
    /// in one write. Chars go into the last op when it is a "paint" op, else into a new one at the end.
    /// </summary>
    public static void WriteHand(string sourceFile, IReadOnlyDictionary<(string Layer, int X, int Y), HandEntry> cells)
    {
        var root = Load(sourceFile);
        foreach (var group in cells.GroupBy(c => c.Key.Layer))
        {
            var layer = FindLayer(root, group.Key);
            var paint = LastPaint(layer);
            foreach (var ((_, x, y), entry) in group.OrderBy(c => c.Key.Y).ThenBy(c => c.Key.X))
            {
                var key = $"{x},{y}";
                if (entry.Paint is { } c)
                {
                    if (paint is null)
                    {
                        if (layer["data"] is not null)
                            throw new InvalidOperationException($"A camada \"{group.Key}\" é de índices (importada do Tiled/CSV): pinte com tiles exatos.");
                        if (layer["ops"] is not JsonArray ops) layer["ops"] = ops = [];
                        paint = [];
                        ops.Add(new JsonObject { ["paint"] = paint, ["nota"] = "pintado à mão no Tecelume" });
                    }
                    paint[key] = c;
                }
                else paint?.Remove(key);

                if (entry.Tile is { } t)
                {
                    if (layer["cellTiles"] is not JsonObject cellTiles) layer["cellTiles"] = cellTiles = [];
                    cellTiles[key] = JsonNode.Parse(t);
                }
                else (layer["cellTiles"] as JsonObject)?.Remove(key);
            }
            // a paint op emptied by undo goes away with its note
            if (paint is { Count: 0 } && layer["ops"] is JsonArray all && all.Count > 0 && ReferenceEquals(all[^1]?["paint"], paint))
                all.RemoveAt(all.Count - 1);
            if (layer["cellTiles"] is JsonObject { Count: 0 }) layer.Remove("cellTiles");
        }
        Save(sourceFile, root);
    }

    private static JsonObject? LastPaint(JsonObject layer) =>
        layer["ops"] is JsonArray { Count: > 0 } ops && ops[^1] is JsonObject last && last["paint"] is JsonObject p ? p : null;

    private static (int X, int Y)? Cell(string key)
    {
        var parts = key.Split(',');
        return parts.Length == 2 && int.TryParse(parts[0].Trim(), out var x) && int.TryParse(parts[1].Trim(), out var y) ? (x, y) : null;
    }

    /// <summary>"Editar todos os iguais": new art for one tile of the tileset, everywhere it is used.</summary>
    public static void SetTileArt(string sourceFile, string tileRef, string imageRelative)
    {
        var root = Load(sourceFile);
        if (root["tileArt"] is not JsonObject art) root["tileArt"] = art = [];
        art[tileRef] = imageRelative;
        Save(sourceFile, root);
    }

    /// <summary>"Editar só este tile": the image becomes a new tile of the tileset, used only on that cell.</summary>
    public static void SetCellTileImage(string sourceFile, string layerName, int x, int y, string imageRelative, string tileName,
        int tileWidth, int tileHeight)
    {
        var root = Load(sourceFile);
        var layer = FindLayer(root, layerName);

        var tileset = root["tileset"];
        JsonArray list;
        if (tileset is JsonArray a) list = a;
        else
        {
            list = [];
            if (tileset is not null)
            {
                root.Remove("tileset");
                list.Add(tileset);
            }
            root["tileset"] = list;
        }
        // same name again (a newer version of the same tile): replace the entry instead of adding another
        foreach (var entry in list.OfType<JsonObject>().Where(e => e["name"]?.GetValue<string>() == tileName).ToList())
            list.Remove(entry);
        list.Add(new JsonObject
        {
            ["image"] = imageRelative,
            ["tileSize"] = new JsonArray(tileWidth, tileHeight),
            ["region"] = new JsonArray(0, 0, tileWidth, tileHeight),
            ["name"] = tileName,
        });

        if (layer["cellTiles"] is not JsonObject cellTiles) layer["cellTiles"] = cellTiles = [];
        cellTiles[$"{x},{y}"] = tileName;
        Save(sourceFile, root);
    }

    /// <summary>Runs <c>node tools/map.mjs render</c> in the conversation's workspace: a new version of the map.</summary>
    public static async Task<(bool Ok, string Output)> RenderAsync(string workspace, string sourceRelative, CancellationToken ct = default)
    {
        var psi = CommandResolver.Create("node", ["tools/map.mjs", "render", sourceRelative], workspace);
        using var p = ChildProcesses.Start(psi);
        var output = new System.Text.StringBuilder();
        var err = p.StandardError.ReadToEndAsync(ct);
        output.Append(await p.StandardOutput.ReadToEndAsync(ct));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            await p.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            ChildProcesses.KillTree(p);
            return (false, "Tempo esgotado ao renderizar o mapa.");
        }
        output.Append(await err);
        return (p.ExitCode == 0, output.ToString().Trim());
    }

    private static JsonObject FindLayer(JsonObject root, string name)
    {
        if (root["layers"] is not JsonArray layers)
            throw new InvalidOperationException("O mapa não tem \"layers\".");
        return layers.OfType<JsonObject>().FirstOrDefault(l => (l["name"]?.GetValue<string>() ?? "") == name)
               ?? throw new InvalidOperationException($"A camada \"{name}\" não existe no map.json.");
    }

    private static JsonObject Load(string file) =>
        JsonNode.Parse(File.ReadAllText(file), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
            as JsonObject ?? throw new InvalidOperationException($"{Path.GetFileName(file)} não é um objeto JSON.");

    private static void Save(string file, JsonObject root)
    {
        KeepHistory(file);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, root.ToJsonString(WriteOpts));
        File.Move(tmp, file, overwrite: true);
    }

    /// <summary>
    /// maps/.historico/&lt;nome&gt;-yyyyMMdd-HHmmss.map.json, the last 30 kept. At most one copy a minute: frequent
    /// saves (Ctrl+S) would otherwise push out every older state.
    /// </summary>
    private static void KeepHistory(string file)
    {
        try
        {
            var dir = Path.Combine(Path.GetDirectoryName(file)!, ".historico");
            Directory.CreateDirectory(dir);
            var stem = Path.GetFileName(file).Replace(".map.json", "", StringComparison.OrdinalIgnoreCase);
            var newest = Directory.GetFiles(dir, stem + "-*.map.json").Max();
            if (newest is not null && DateTime.TryParseExact(Path.GetFileName(newest)[(stem.Length + 1)..^".map.json".Length], "yyyyMMdd-HHmmss",
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at)
                && DateTime.Now - at < TimeSpan.FromMinutes(1))
                return;
            File.Copy(file, Path.Combine(dir, $"{stem}-{DateTime.Now:yyyyMMdd-HHmmss}.map.json"), overwrite: true);
            foreach (var old in Directory.GetFiles(dir, stem + "-*.map.json").OrderByDescending(f => f).Skip(HistoryKept))
                File.Delete(old);
        }
        catch (IOException) { /* history is best effort */ }
        catch (UnauthorizedAccessException) { }
    }
}
