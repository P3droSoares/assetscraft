using System.Text;
using System.Xml;

namespace AssetsCraft.Core.Projects;

/// <summary>
/// Copies the linked game's existing map files (text grids, Tiled .tmx/.tsx, MonoGame Tilemap XML, CSV…) into a map
/// conversation (references/game-maps/), so Claude exports new maps in the very same format and conventions. Like
/// <see cref="GameStyleSample"/>, Claude only sees the copy and gets no access to the game folder.
/// </summary>
public static class GameMapsSample
{
    public const string Folder = "references/game-maps";
    private const int MaxFiles = 60;
    private const long MaxBytes = 2_000_000;
    private const long MaxTotalBytes = 12_000_000;
    private const int MaxScanned = 4000;

    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
        { "bin", "obj", ".git", ".vs", ".idea", "node_modules", ".config", "fonts", "font", "audio", "music", "sfx", "sounds" };

    private static readonly string[] MapDirWords = ["map", "level", "stage", "world", "room", "tilemap"];
    private static readonly string[] MapExtensions = [".tmx", ".tsx", ".tmj", ".tsj", ".ldtk", ".txt", ".xml", ".csv", ".json", ".map"];

    /// <summary>Folder names that hold the game's maps (the first one found is the default "dest" folder).</summary>
    private static readonly string[] MapFolderNames = ["maps", "Maps", "levels", "Levels", "tilemaps", "Tilemaps", "map", "Map"];

    /// <summary>
    /// Folder (relative to the Content root, with "/") where the game keeps its maps: an existing "maps"/"levels"
    /// folder up to two levels deep, or "Maps" when there is none.
    /// </summary>
    public static string MapsFolder(GameProject game)
    {
        try
        {
            var root = game.ContentRoot;
            foreach (var name in MapFolderNames)
                if (Directory.Exists(Path.Combine(root, name))) return name;
            foreach (var sub in Directory.EnumerateDirectories(root))
            {
                if (SkipDirs.Contains(Path.GetFileName(sub))) continue;
                foreach (var name in MapFolderNames)
                    if (Directory.Exists(Path.Combine(sub, name))) return Path.GetFileName(sub) + "/" + name;
            }
        }
        catch { /* unreadable: default */ }
        return "Maps";
    }

    /// <summary>
    /// Refreshes the sample: every map file of the game (which ones the code loads), the code that turns them into
    /// tiles (loaders, renderers, catalogs, map generator scripts), the texture atlases and the tileset images the maps
    /// point to. Returns how many map files it holds; never throws.
    /// </summary>
    public static int Sync(SpriteProject project, GameProject? game)
    {
        var dest = Path.Combine(project.Path, Folder);
        try
        {
            var picked = game is { Exists: true } ? Pick(game) : [];
            if (picked.Count == 0)
            {
                if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
                return 0;
            }
            Directory.CreateDirectory(dest);
            var keep = new HashSet<string>(StringComparer.Ordinal) { Path.Combine(dest, "INDEX.md") };
            var sources = SourceFiles(game!);
            var mapRels = picked.Select(p => Path.GetRelativePath(game!.ContentRoot, p.File.FullName).Replace('\\', '/')).ToList();
            var usage = FindUsage(game!, sources, mapRels);

            var index = new StringBuilder()
                .AppendLine($"# Mapas do jogo: {game!.Name}")
                .AppendLine()
                .AppendLine("Cópia (só leitura) dos mapas que já existem no projeto do jogo, do código que os desenha e dos atlas.")
                .AppendLine("- Para **mostrar/renderizar um mapa que já existe**: `node tools/map.mjs import references/game-maps/<arquivo>`.")
                .AppendLine("  Mapas em texto (1 caractere por tile) precisam das regras do jogo para virar tiles: leia o código em `code/`.")
                .AppendLine("- Para **mapas novos**: gere no MESMO formato (mesmas seções, legenda, cabeçalho e pasta).")
                .AppendLine()
                .AppendLine($"Pasta de mapas do jogo (padrão para \"dest\"): `{MapsFolder(game)}/` (relativa a Content).")
                .AppendLine()
                .AppendLine("## Mapas")
                .AppendLine()
                .AppendLine("| arquivo | origem (relativa a Content) | formato | tamanho | usado pelo jogo |")
                .AppendLine("|---|---|---|---|---|");
            var extraImages = new List<string>();
            for (var i = 0; i < picked.Count; i++)
            {
                var (file, format) = picked[i];
                var name = mapRels[i].Replace('/', '_');
                CopyIfChanged(file, Path.Combine(dest, name), keep);
                var used = usage.TryGetValue(mapRels[i], out var u) ? string.Join("<br>", u) : "—";
                index.AppendLine($"| {name} | {mapRels[i]} | {format} | {file.Length / 1024.0:0.#} KB | {used} |");
                if (file.Extension is ".tmx" or ".tsx" or ".xml") extraImages.AddRange(ReferencedImages(file));
            }

            // tileset images the .tmx/.tsx/Tilemap XML point to, next to the maps (import finds them by name)
            foreach (var img in extraImages.Distinct())
            {
                var info = new FileInfo(img);
                if (!info.Exists || info.Length > MaxImageBytes) continue;
                var rel = RelName(game, info.FullName);
                CopyIfChanged(info, Path.Combine(dest, rel), keep);
            }

            // texture atlases (MonoGame TextureAtlas XML + PNG): tiles and objects by region name
            var atlases = Atlases(game);
            if (atlases.Count > 0)
            {
                index.AppendLine().AppendLine("## Atlas (use com `\"tileset\": { \"atlas\": \"references/game-maps/atlas/<arquivo>.xml\" }`)").AppendLine();
                foreach (var (xml, png) in atlases)
                {
                    var xn = RelName(game, xml.FullName);
                    CopyIfChanged(xml, Path.Combine(dest, "atlas", xn), keep);
                    if (png is not null) CopyIfChanged(png, Path.Combine(dest, "atlas", RelName(game, png.FullName)), keep);
                    index.AppendLine($"- `atlas/{xn}`{(png is null ? " (imagem não encontrada)" : $" + `atlas/{RelName(game, png.FullName)}`")}");
                }
            }

            // the code that reads and draws the maps: the rules a render must reproduce
            var code = PickCode(game, sources, mapRels);
            if (code.Count > 0)
            {
                index.AppendLine().AppendLine("## Código do jogo ligado aos mapas (`code/`)").AppendLine()
                     .AppendLine("Como o jogo lê cada caractere/tile, escolhe as bordas (máscara de vizinhos) e desenha objetos. Para renderizar")
                     .AppendLine("um mapa em texto igual ao jogo, traduza essas regras para `maps/<nome>.rules.js` (veja o CLAUDE.md).").AppendLine();
                foreach (var f in code)
                {
                    var cn = Path.GetRelativePath(game.Path, f.FullName).Replace('\\', '/');
                    CopyIfChanged(f, Path.Combine(dest, "code", cn.Replace('/', '_')), keep);
                    index.AppendLine($"- `code/{cn.Replace('/', '_')}` ← {cn} ({f.Length / 1024.0:0.#} KB)");
                }
            }

            foreach (var old in Directory.EnumerateFiles(dest, "*", SearchOption.AllDirectories).ToList().Where(f => !keep.Contains(f)))
                File.Delete(old);
            File.WriteAllText(Path.Combine(dest, "INDEX.md"), index.ToString());
            return picked.Count;
        }
        catch
        {
            return Directory.Exists(dest) ? Directory.EnumerateFiles(dest).Count(f => !f.EndsWith("INDEX.md", StringComparison.Ordinal)) : 0;
        }
    }

    private const long MaxImageBytes = 8_000_000;
    private const long MaxCodeBytes = 300_000;
    private const long MaxCodeTotal = 2_000_000;
    private const int MaxCodeFiles = 14;

    private static string RelName(GameProject game, string full)
    {
        var root = full.StartsWith(Path.GetFullPath(game.ContentRoot), StringComparison.Ordinal) ? game.ContentRoot : game.Path;
        return Path.GetRelativePath(root, full).Replace('\\', '/').Replace('/', '_');
    }

    private static void CopyIfChanged(FileInfo source, string target, HashSet<string> keep)
    {
        keep.Add(target);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var existing = new FileInfo(target);
        if (!existing.Exists || existing.Length != source.Length || existing.LastWriteTimeUtc < source.LastWriteTimeUtc)
            source.CopyTo(target, overwrite: true);
    }

    /// <summary>Source files of the game (code and generator scripts), outside bin/obj.</summary>
    private static List<FileInfo> SourceFiles(GameProject game)
    {
        var list = new List<FileInfo>();
        var stack = new Stack<string>([game.Path]);
        var scanned = 0;
        while (stack.Count > 0 && scanned < 6000)
        {
            var dir = stack.Pop();
            try
            {
                foreach (var d in Directory.EnumerateDirectories(dir))
                    if (!SkipDirs.Contains(Path.GetFileName(d)) && !Path.GetFileName(d).StartsWith('.')) stack.Push(d);
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    scanned++;
                    var ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext is not (".cs" or ".js" or ".mjs" or ".ts" or ".py" or ".gd" or ".lua")) continue;
                    var info = new FileInfo(f);
                    if (info.Length is > 0 and <= MaxCodeBytes) list.Add(info);
                }
            }
            catch { /* unreadable folder */ }
        }
        return list;
    }

    /// <summary>"maps/wilds.txt" → ["Scenes/GameAssets.cs:9 `public const string Map = …`"].</summary>
    private static Dictionary<string, List<string>> FindUsage(GameProject game, List<FileInfo> sources, List<string> mapRels)
    {
        var usage = new Dictionary<string, List<string>>();
        var names = mapRels.ToDictionary(r => r, r => r);
        foreach (var f in sources.Where(f => f.Extension == ".cs"))
        {
            string[] lines;
            try { lines = File.ReadAllLines(f.FullName); } catch { continue; }
            for (var i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains('"')) continue;
                foreach (var rel in mapRels)
                {
                    if (!lines[i].Contains('"' + rel + '"', StringComparison.OrdinalIgnoreCase)) continue;
                    var where = $"{Path.GetRelativePath(game.Path, f.FullName).Replace('\\', '/')}:{i + 1}";
                    var text = lines[i].Trim();
                    if (text.Length > 90) text = text[..90] + "…";
                    if (!usage.TryGetValue(rel, out var list)) usage[rel] = list = [];
                    if (list.Count < 3) list.Add($"{where} `{text.Replace("|", "\\|")}`");
                }
            }
        }
        return usage;
    }

    private static readonly string[] CodeNameWords = ["map", "tile", "ground", "terrain", "level", "world", "atlas", "catalog", "objecttype", "renderer"];
    private static readonly string[] CodeContentWords = ["GroundTile", "Tilemap", "TextureAtlas", "GetRegion", "TileGrid", "[chao]", "autotile", "mask"];

    /// <summary>The code most related to maps: loaders of the map files, renderers, tile/objects catalogs, generators.</summary>
    private static List<FileInfo> PickCode(GameProject game, List<FileInfo> sources, List<string> mapRels)
    {
        var scored = new List<(FileInfo File, int Score)>();
        foreach (var f in sources)
        {
            var rel = Path.GetRelativePath(game.Path, f.FullName).Replace('\\', '/').ToLowerInvariant();
            var name = Path.GetFileNameWithoutExtension(f.Name).ToLowerInvariant();
            var score = 0;
            if (CodeNameWords.Any(w => name.Contains(w))) score += 3;
            if (f.Extension != ".cs" && rel.Contains("map")) score += 4; // map generator scripts (tools/maps/*.js)
            string text;
            try { text = File.ReadAllText(f.FullName); } catch { continue; }
            if (mapRels.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase))) score += 2;
            if (text.Contains("maps/", StringComparison.Ordinal)) score += 1;
            score += CodeContentWords.Count(w => text.Contains(w, StringComparison.Ordinal));
            if (rel.Contains("test")) score -= 3;
            if (score >= 4) scored.Add((f, score));
        }
        var picked = new List<FileInfo>();
        long total = 0;
        foreach (var (f, _) in scored.OrderByDescending(x => x.Score).ThenBy(x => x.File.Length))
        {
            if (picked.Count >= MaxCodeFiles || total + f.Length > MaxCodeTotal) continue;
            picked.Add(f);
            total += f.Length;
        }
        return picked;
    }

    /// <summary>MonoGame TextureAtlas XMLs of the game with their PNG.</summary>
    private static List<(FileInfo Xml, FileInfo? Png)> Atlases(GameProject game)
    {
        var list = new List<(FileInfo, FileInfo?)>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(game.ContentRoot, "*.xml", SearchOption.AllDirectories))
            {
                if (f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") || f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
                var info = new FileInfo(f);
                if (info.Length > 4_000_000 || XmlRoot(f) != "TextureAtlas") continue;
                string? texture = null;
                try
                {
                    using var reader = XmlReader.Create(f, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
                    while (reader.Read())
                        if (reader.NodeType == XmlNodeType.Element && reader.Name == "Texture") { texture = reader.ReadElementContentAsString().Trim(); break; }
                }
                catch { /* keep going */ }
                var candidates = new List<string>();
                if (texture is not null)
                {
                    candidates.Add(Path.Combine(game.ContentRoot, texture + ".png"));
                    candidates.Add(Path.Combine(Path.GetDirectoryName(f)!, Path.GetFileName(texture) + ".png"));
                }
                candidates.Add(Path.ChangeExtension(f, ".png"));
                var png = candidates.Select(c => new FileInfo(c)).FirstOrDefault(c => c.Exists && c.Length <= MaxImageBytes);
                list.Add((info, png));
                if (list.Count >= 4) break;
            }
        }
        catch { /* unreadable */ }
        return list;
    }

    /// <summary>Images a Tiled map/tileset or a Tilemap XML points to (resolved next to the original file).</summary>
    private static IEnumerable<string> ReferencedImages(FileInfo file)
    {
        string text;
        try { text = File.ReadAllText(file.FullName); } catch { yield break; }
        var dir = file.DirectoryName!;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, "<image[^>]*source=\"([^\"]+)\""))
            yield return Path.GetFullPath(Path.Combine(dir, m.Groups[1].Value));
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, "<tileset[^>]*source=\"([^\"]+\\.tsx)\""))
        {
            var tsx = new FileInfo(Path.GetFullPath(Path.Combine(dir, m.Groups[1].Value)));
            if (tsx.Exists) foreach (var img in ReferencedImages(tsx)) yield return img;
        }
    }

    private static List<(FileInfo File, string Format)> Pick(GameProject game)
    {
        var found = new List<(FileInfo File, string Format, bool InMapDir)>();
        var scanned = 0;
        var stack = new Stack<string>([game.ContentRoot]);
        while (stack.Count > 0 && scanned < MaxScanned)
        {
            var dir = stack.Pop();
            List<string> subdirs, files;
            try
            {
                subdirs = Directory.EnumerateDirectories(dir).ToList();
                files = Directory.EnumerateFiles(dir).ToList();
            }
            catch
            {
                continue;
            }
            foreach (var d in subdirs)
                if (!SkipDirs.Contains(Path.GetFileName(d))) stack.Push(d);
            var inMapDir = MapDirWords.Any(w => Path.GetRelativePath(game.ContentRoot, dir).Contains(w, StringComparison.OrdinalIgnoreCase));
            foreach (var f in files)
            {
                if (++scanned > MaxScanned) break;
                var info = new FileInfo(f);
                if (info.Length == 0 || info.Length > MaxBytes) continue;
                var ext = info.Extension.ToLowerInvariant();
                if (!MapExtensions.Contains(ext)) continue;
                var format = Classify(info, ext, inMapDir);
                if (format is not null) found.Add((info, format, inMapDir));
            }
        }
        // every map (the user may ask for any of them), map folders first
        long total = 0;
        var list = new List<(FileInfo, string)>();
        foreach (var x in found.OrderByDescending(x => x.InMapDir).ThenBy(x => x.File.FullName, StringComparer.Ordinal))
        {
            if (list.Count >= MaxFiles || total + x.File.Length > MaxTotalBytes) continue;
            list.Add((x.File, x.Format));
            total += x.File.Length;
        }
        return list;
    }

    /// <summary>What kind of map file it is, or null when it is not a map.</summary>
    private static string? Classify(FileInfo file, string ext, bool inMapDir)
    {
        switch (ext)
        {
            case ".tmx": return "Tiled TMX";
            case ".tsx": return "Tiled tileset (TSX)";
            case ".tmj": return "Tiled JSON";
            case ".tsj": return "Tiled tileset JSON";
            case ".ldtk": return "LDtk";
        }
        if (ext == ".xml")
        {
            var root = XmlRoot(file.FullName);
            return root switch
            {
                "Tilemap" => "MonoGame Tilemap XML",
                "map" => "Tiled TMX (xml)",
                "tileset" => "Tiled tileset",
                "TextureAtlas" => null, // atlases are copied apart
                _ when inMapDir && root is not null && root != "XnaContent" => $"XML <{root}>",
                _ => null,
            };
        }
        if (!inMapDir) return null; // .txt/.csv/.json/.map anywhere else are rarely maps
        return ext switch
        {
            ".csv" => "CSV",
            ".json" => "JSON",
            ".txt" or ".map" => LooksLikeGrid(file.FullName) ? "texto em grade (1 caractere por tile)" : null,
            _ => null,
        };
    }

    private static string? XmlRoot(string path)
    {
        try
        {
            using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            while (reader.Read())
                if (reader.NodeType == XmlNodeType.Element) return reader.Name;
        }
        catch { /* not xml */ }
        return null;
    }

    /// <summary>Several lines of the same length made of symbols: a char-per-tile grid.</summary>
    private static bool LooksLikeGrid(string path)
    {
        try
        {
            var lines = File.ReadLines(path).Take(400).Select(l => l.TrimEnd()).Where(l => l.Length >= 4 && !l.StartsWith("//")).ToList();
            return lines.GroupBy(l => l.Length).Any(g => g.Count() >= 4);
        }
        catch
        {
            return false;
        }
    }
}
