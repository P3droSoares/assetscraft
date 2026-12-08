using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace AssetsCraft.Core.Projects;

/// <summary>
/// The game's Content.mgcb. MonoGame only puts into the build what it lists, so a file sent to Content/ that it does not
/// list (a map's new tile layer) is missing when the game runs, and the game closes while loading it. This adds the
/// entries of the files the app sends and removes them again; files the game's .csproj already copies to its output
/// are left alone, and nothing else in the file is touched.
/// </summary>
public static class ContentPipeline
{
    private static readonly StringComparison PathCompare =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static readonly string[] TextureExtensions = [".png", ".jpg", ".jpeg", ".bmp"];

    /// <summary>The .mgcb in the game's Content folder, if it has one.</summary>
    public static string? MgcbOf(GameProject game)
    {
        try { return Directory.EnumerateFiles(game.ContentRoot, "*.mgcb").OrderBy(f => f.Length).FirstOrDefault(); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Adds an entry for each file inside Content that the build would leave out (not in the .mgcb, not copied by the
    /// .csproj). Returns the full paths of the files it added; empty when the game has no .mgcb.
    /// </summary>
    public static List<string> Register(GameProject game, IEnumerable<string> files)
    {
        if (MgcbOf(game) is not { } mgcb) return [];
        var (text, bom) = ReadText(mgcb);
        var listed = Listed(text);
        var copied = CsprojCopies(game);
        var nl = text.Contains("\r\n") ? "\r\n" : "\n";
        var sb = new StringBuilder(text);
        var added = new List<string>();
        foreach (var file in files.Select(Path.GetFullPath).Distinct())
        {
            if (Relative(game, file) is not { } rel || !File.Exists(file)) continue;
            if (listed.Any(l => string.Equals(l, rel, PathCompare)) || copied.Any(g => g.IsMatch(Slashes(file)))) continue;
            if (sb.Length > 0 && !EndsWithNewline(sb)) sb.Append(nl);
            sb.Append(nl).Append(string.Join(nl, Entry(rel))).Append(nl);
            listed.Add(rel);
            added.Add(file);
        }
        if (added.Count > 0) WriteText(mgcb, sb.ToString(), bom);
        return added;
    }

    /// <summary>Removes the entries of these files (each "#begin" block and the blank line before it).</summary>
    public static void Unregister(GameProject game, IEnumerable<string> files)
    {
        if (MgcbOf(game) is not { } mgcb) return;
        var rels = files.Select(f => Relative(game, Path.GetFullPath(f))).OfType<string>().ToList();
        if (rels.Count == 0) return;
        var (text, bom) = ReadText(mgcb);
        var nl = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        var changed = false;
        foreach (var rel in rels)
        {
            var start = lines.FindIndex(l => l.StartsWith("#begin ", StringComparison.Ordinal) &&
                                             string.Equals(l[7..].Trim().Replace('\\', '/'), rel, PathCompare));
            if (start < 0) continue;
            var end = start + 1;
            while (end < lines.Count && lines[end].StartsWith('/')) end++;
            // the block must be this file's (its /copy: or /build: names it): never cut something else
            if (!lines.Skip(start + 1).Take(end - start - 1).Any(l => string.Equals(EntryTarget(l), rel, PathCompare))) continue;
            if (start > 0 && lines[start - 1].Trim().Length == 0) start--;
            lines.RemoveRange(start, end - start);
            changed = true;
        }
        if (changed) WriteText(mgcb, string.Join(nl, lines), bom);
    }

    /// <summary>The block MonoGame's editor writes for a file: textures are built, everything else copied as is.</summary>
    private static IEnumerable<string> Entry(string rel)
    {
        yield return "#begin " + rel;
        if (TextureExtensions.Contains(Path.GetExtension(rel).ToLowerInvariant()))
        {
            yield return "/importer:TextureImporter";
            yield return "/processor:TextureProcessor";
            yield return "/processorParam:ColorKeyEnabled=False";
            yield return "/processorParam:GenerateMipmaps=False";
            yield return "/processorParam:PremultiplyAlpha=True";
            yield return "/processorParam:ResizeToPowerOfTwo=False";
            yield return "/processorParam:MakeSquare=False";
            yield return "/processorParam:TextureFormat=Color";
            yield return "/build:" + rel;
        }
        else yield return "/copy:" + rel;
    }

    /// <summary>Files the .mgcb builds or copies ("/build:a.png", "/build:a.png;b.png", "/copy:a.xml").</summary>
    private static List<string> Listed(string text) =>
        text.Replace("\r\n", "\n").Split('\n').Select(EntryTarget).OfType<string>().ToList();

    private static string? EntryTarget(string line)
    {
        var l = line.Trim();
        string? value = l.StartsWith("/build:", StringComparison.Ordinal) ? l[7..]
            : l.StartsWith("/copy:", StringComparison.Ordinal) ? l[6..] : null;
        return value?.Split(';')[0].Trim().Replace('\\', '/');
    }

    /// <summary>"maps/capitulo1/chao-2.xml" for a file inside Content; null outside it.</summary>
    private static string? Relative(GameProject game, string full)
    {
        var root = Path.GetFullPath(game.ContentRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(root, PathCompare) ? Slashes(full[root.Length..]) : null;
    }

    /// <summary>
    /// The .csproj items copied to the output (CopyToOutputDirectory), as patterns over full paths: those files reach
    /// the game without the .mgcb, and listing them too would copy them twice.
    /// </summary>
    private static List<Regex> CsprojCopies(GameProject game)
    {
        var list = new List<Regex>();
        if (GameRunner.FindProject(game) is not { } csproj) return list;
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(csproj))!;
            foreach (var item in XDocument.Load(csproj).Descendants())
            {
                var copy = item.Attribute("CopyToOutputDirectory")?.Value
                           ?? item.Elements().FirstOrDefault(e => e.Name.LocalName == "CopyToOutputDirectory")?.Value;
                if (copy is null || copy.Trim().Equals("Never", StringComparison.OrdinalIgnoreCase)) continue;
                var include = item.Attribute("Include")?.Value ?? item.Attribute("Update")?.Value;
                if (include is null) continue;
                foreach (var glob in include.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (glob.Contains("$(")) continue;
                    list.Add(GlobRegex(Slashes(Path.GetFullPath(Path.Combine(dir, glob.Replace('\\', Path.DirectorySeparatorChar))))));
                }
            }
        }
        catch { /* unreadable project: assume it copies nothing */ }
        return list;
    }

    /// <summary>MSBuild glob: "**/" any folders, "*" any name part, "?" one character.</summary>
    private static Regex GlobRegex(string glob)
    {
        var sb = new StringBuilder("^");
        for (var i = 0; i < glob.Length; i++)
        {
            if (glob[i] == '*' && i + 1 < glob.Length && glob[i + 1] == '*')
            {
                sb.Append("(?:.*/)?");
                i++;
                if (i + 1 < glob.Length && glob[i + 1] == '/') i++;
            }
            else if (glob[i] == '*') sb.Append("[^/]*");
            else if (glob[i] == '?') sb.Append("[^/]");
            else sb.Append(Regex.Escape(glob[i].ToString()));
        }
        sb.Append('$');
        return new Regex(sb.ToString(), OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None);
    }

    private static string Slashes(string path) => path.Replace('\\', '/');

    private static bool EndsWithNewline(StringBuilder sb) => sb[^1] == '\n';

    private static (string Text, bool Bom) ReadText(string file)
    {
        var bytes = File.ReadAllBytes(file);
        var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        return (new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)), bom);
    }

    /// <summary>Written beside and moved over, so a failed write never leaves half a .mgcb.</summary>
    private static void WriteText(string file, string text, bool bom)
    {
        var tmp = file + ".tecelume.tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(bom));
        File.Move(tmp, file, overwrite: true);
    }
}
