using System.Text.Json.Nodes;

namespace AssetsCraft.Core.Maps;

/// <summary>Layer management from the map painter: add, rename, delete, reorder and show/hide layers in the source.</summary>
public static partial class MapEditor
{
    private static JsonArray Layers(JsonObject root) =>
        root["layers"] as JsonArray ?? throw new InvalidOperationException("O mapa não tem \"layers\".");

    private static string NameOf(JsonNode? l) => l is JsonObject o ? o["name"]?.GetValue<string>() ?? "" : "";

    /// <summary>New empty text layer right above <paramref name="above"/> (or on top).</summary>
    public static void AddLayer(string sourceFile, string name, string? above)
    {
        var root = Load(sourceFile);
        var layers = Layers(root);
        if (layers.Any(l => NameOf(l) == name)) throw new InvalidOperationException($"Já existe uma camada \"{name}\".");
        var index = above is null ? layers.Count : layers.Select(NameOf).ToList().IndexOf(above) + 1;
        if (index <= 0) index = layers.Count;
        layers.Insert(index, new JsonObject { ["name"] = name, ["fill"] = " ", ["nota"] = "criada no Tecelume" });
        Save(sourceFile, root);
    }

    /// <summary>Renames a layer and every reference to it in the exports ("layers": ["x", {"layer": "x"}]).</summary>
    public static void RenameLayer(string sourceFile, string from, string to)
    {
        var root = Load(sourceFile);
        var layers = Layers(root);
        if (layers.Any(l => NameOf(l) == to)) throw new InvalidOperationException($"Já existe uma camada \"{to}\".");
        var layer = FindLayer(root, from);
        layer["name"] = to;
        RenameRefs(root["exports"], from, to);
        RenameRefs(root["export"], from, to);
        Save(sourceFile, root);
    }

    private static void RenameRefs(JsonNode? node, string from, string to)
    {
        switch (node)
        {
            case JsonArray arr:
                for (var i = 0; i < arr.Count; i++)
                {
                    if (arr[i] is JsonValue v && v.TryGetValue<string>(out var s) && s == from) arr[i] = to;
                    else RenameRefs(arr[i], from, to);
                }
                break;
            case JsonObject obj:
                foreach (var key in obj.Select(k => k.Key).ToList())
                {
                    if (key is "layer" or "layers" && obj[key] is JsonValue v && v.TryGetValue<string>(out var s) && s == from) obj[key] = to;
                    else RenameRefs(obj[key], from, to);
                }
                break;
        }
    }

    public static void DeleteLayer(string sourceFile, string name)
    {
        var root = Load(sourceFile);
        var layers = Layers(root);
        if (layers.Count <= 1) throw new InvalidOperationException("O mapa precisa de pelo menos uma camada.");
        layers.Remove(FindLayer(root, name));
        Save(sourceFile, root);
    }

    /// <summary>Moves a layer up (+1, drawn later = on top) or down (-1).</summary>
    public static void MoveLayer(string sourceFile, string name, int delta)
    {
        var root = Load(sourceFile);
        var layers = Layers(root);
        var layer = FindLayer(root, name);
        var i = layers.IndexOf(layer);
        var j = Math.Clamp(i + delta, 0, layers.Count - 1);
        if (i == j) return;
        layers.RemoveAt(i);
        layers.Insert(j, layer);
        Save(sourceFile, root);
    }

    /// <summary>"visible": false in the source: the layer stays in the file but isn't drawn in the render.</summary>
    public static void SetLayerVisible(string sourceFile, string name, bool visible)
    {
        var root = Load(sourceFile);
        var layer = FindLayer(root, name);
        if (visible) layer.Remove("visible");
        else layer["visible"] = false;
        Save(sourceFile, root);
    }

    /// <summary>Fill char of a layer (what empty cells start as).</summary>
    public static void SetLayerFill(string sourceFile, string name, char fill)
    {
        var root = Load(sourceFile);
        FindLayer(root, name)["fill"] = fill.ToString();
        Save(sourceFile, root);
    }
}
