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

    /// <param name="chars">Terrain painted per cell: the char the map file (and the game's .txt) gets.</param>
    /// <param name="tiles">Exact tile per cell (only the drawing changes); null = back to what the legend/rules give.</param>
    public static void ApplyPaint(string sourceFile, string layerName,
        IReadOnlyDictionary<(int X, int Y), char> chars, IReadOnlyDictionary<(int X, int Y), int?> tiles)
    {
        var root = Load(sourceFile);
        var layer = FindLayer(root, layerName);

        if (chars.Count > 0)
        {
            if (layer["data"] is not null)
                throw new InvalidOperationException($"A camada \"{layerName}\" é de índices (importada do Tiled/CSV): pinte com tiles exatos.");
            var ops = layer["ops"] as JsonArray;
            if (ops is null) layer["ops"] = ops = [];
            // consecutive paintings merge into the last op; anything Claude added after it starts a new one
            var paint = ops.Count > 0 && ops[^1] is JsonObject last && last["paint"] is JsonObject p ? p : null;
            if (paint is null)
            {
                paint = [];
                ops.Add(new JsonObject { ["paint"] = paint, ["nota"] = "pintado à mão no Tecelume" });
            }
            foreach (var ((x, y), c) in chars.OrderBy(k => k.Key.Y).ThenBy(k => k.Key.X))
                paint[$"{x},{y}"] = c.ToString();
        }

        // an exact tile wins over the terrain: painting terrain on a cell drops its exact tile
        var cellTiles = layer["cellTiles"] as JsonObject;
        foreach (var key in chars.Keys)
            cellTiles?.Remove($"{key.X},{key.Y}");
        if (tiles.Count > 0)
        {
            if (cellTiles is null) layer["cellTiles"] = cellTiles = [];
            foreach (var ((x, y), t) in tiles.OrderBy(k => k.Key.Y).ThenBy(k => k.Key.X))
            {
                if (t is { } index) cellTiles[$"{x},{y}"] = index;
                else cellTiles.Remove($"{x},{y}");
            }
        }
        if (cellTiles is { Count: 0 }) layer.Remove("cellTiles");

        Save(sourceFile, root);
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

    /// <summary>maps/.historico/&lt;nome&gt;-yyyyMMdd-HHmmss.map.json, the last 30 kept.</summary>
    private static void KeepHistory(string file)
    {
        try
        {
            var dir = Path.Combine(Path.GetDirectoryName(file)!, ".historico");
            Directory.CreateDirectory(dir);
            var stem = Path.GetFileName(file).Replace(".map.json", "", StringComparison.OrdinalIgnoreCase);
            File.Copy(file, Path.Combine(dir, $"{stem}-{DateTime.Now:yyyyMMdd-HHmmss}.map.json"), overwrite: true);
            foreach (var old in Directory.GetFiles(dir, stem + "-*.map.json").OrderByDescending(f => f).Skip(HistoryKept))
                File.Delete(old);
        }
        catch (IOException) { /* history is best effort */ }
        catch (UnauthorizedAccessException) { }
    }
}
