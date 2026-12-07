using System.IO.Compression;
using System.Text;

namespace AssetsCraft.Core.Sessions;

/// <summary>
/// A zipped folder attached to a request: extracted by the app (not by Claude, which needs no unzip permission)
/// into a folder of the project, with limits against zip bombs and paths that escape the folder.
/// </summary>
public static class ReferenceArchive
{
    public const int MaxEntries = 5000;
    public const long MaxTotalBytes = 1L << 30;      // 1 GB uncompressed
    public const long MaxEntryBytes = 256L << 20;    // 256 MB per file
    private const int ListedFiles = 60;

    public sealed record Result(string Folder, int Files, long Bytes, int Skipped, string Index);

    public static bool IsArchive(string path) => Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Extracts <paramref name="zipPath"/> into a new folder under <paramref name="parentDir"/> named after the zip
    /// (name-2, name-3… if taken). A single top folder inside the zip is unwrapped. Returns what was extracted.
    /// </summary>
    public static Result Extract(string zipPath, string parentDir)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var entries = zip.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name))                      // folders have no name
            .Where(e => !IsJunk(e.FullName))
            .ToList();
        if (entries.Count == 0) throw new InvalidDataException("o zip está vazio");
        if (entries.Count > MaxEntries) throw new InvalidDataException($"o zip tem {entries.Count} arquivos (máximo {MaxEntries})");
        var total = entries.Sum(e => e.Length);
        if (total > MaxTotalBytes) throw new InvalidDataException($"o zip descompactado teria {total >> 20} MB (máximo {MaxTotalBytes >> 20} MB)");

        // "pasta.zip" with everything inside "pasta/": drop that level
        var prefix = CommonTopFolder(entries.Select(e => Normalize(e.FullName)));

        Directory.CreateDirectory(parentDir);
        var name = SafeName(Path.GetFileNameWithoutExtension(zipPath));
        var dest = Path.Combine(parentDir, name);
        for (var i = 2; Directory.Exists(dest) || File.Exists(dest); i++) dest = Path.Combine(parentDir, $"{name}-{i}");
        var root = Path.GetFullPath(dest) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(dest);

        var written = new List<(string Rel, long Size)>();
        var skipped = 0;
        foreach (var e in entries)
        {
            var rel = Normalize(e.FullName);
            if (prefix.Length > 0) rel = rel[prefix.Length..];
            var target = Path.GetFullPath(Path.Combine(dest, rel));
            // zip slip: "../x", absolute paths, links — anything that would land outside the folder
            if (rel.Length == 0 || !target.StartsWith(root, StringComparison.Ordinal) || e.Length > MaxEntryBytes || IsLink(e))
            {
                skipped++;
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var input = e.Open())
            using (var output = File.Create(target))
                CopyLimited(input, output, MaxEntryBytes);
            written.Add((rel, e.Length));
        }

        return new Result(dest, written.Count, written.Sum(w => w.Size), skipped, BuildIndex(written));
    }

    private static string BuildIndex(List<(string Rel, long Size)> files)
    {
        var sb = new StringBuilder();
        var byKind = files.GroupBy(f => ProjectSession.ReferenceKind(f.Rel)).OrderByDescending(g => g.Count());
        sb.AppendLine("  conteúdo: " + string.Join(", ", byKind.Select(g => $"{g.Count()} {g.Key}")));
        foreach (var f in files.OrderBy(f => f.Rel.Count(c => c == '/')).ThenBy(f => f.Rel, StringComparer.OrdinalIgnoreCase).Take(ListedFiles))
            sb.AppendLine($"  - {f.Rel} ({FormatSize(f.Size)})");
        if (files.Count > ListedFiles) sb.AppendLine($"  - … e mais {files.Count - ListedFiles} arquivos (use Glob/ls para ver tudo)");
        return sb.ToString();
    }

    private static string Normalize(string p) => p.Replace('\\', '/').TrimStart('/');

    private static bool IsJunk(string fullName)
    {
        var p = Normalize(fullName);
        var file = p[(p.LastIndexOf('/') + 1)..];
        return p.StartsWith("__MACOSX/", StringComparison.Ordinal) || p.Contains("/__MACOSX/") ||
               file is ".DS_Store" or "Thumbs.db" or "desktop.ini" || file.StartsWith("._", StringComparison.Ordinal);
    }

    private static string CommonTopFolder(IEnumerable<string> paths)
    {
        string? top = null;
        foreach (var p in paths)
        {
            var i = p.IndexOf('/');
            if (i <= 0) return "";
            var first = p[..(i + 1)];
            if (top is null) top = first;
            else if (top != first) return "";
        }
        return top ?? "";
    }

    // Unix symlinks are stored with the S_IFLNK bits in the high word of the external attributes
    private static bool IsLink(ZipArchiveEntry e) => ((e.ExternalAttributes >> 16) & 0xF000) == 0xA000;

    private static void CopyLimited(Stream input, Stream output, long max)
    {
        var buffer = new byte[81920];
        long total = 0;
        int n;
        while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += n;
            if (total > max) throw new InvalidDataException("um arquivo do zip é maior do que declarado");
            output.Write(buffer, 0, n);
        }
    }

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().Trim('.');
        return clean.Length == 0 ? "zip" : clean;
    }

    private static string FormatSize(long bytes) =>
        bytes >= 1 << 20 ? $"{bytes / 1048576.0:0.#} MB" : bytes >= 1024 ? $"{bytes / 1024.0:0.#} KB" : $"{bytes} B";
}
