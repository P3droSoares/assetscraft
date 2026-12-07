namespace AssetsCraft.Desktop.ViewModels;

public enum DiffOp { Same, Removed, Added }

/// <summary>Line diff (Myers O(ND)) between two texts: a list of (op, old line index, new line index).</summary>
public static class LineDiff
{
    public readonly record struct Edit(DiffOp Op, int Old, int New);

    public static string[] SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var lines = text.Replace("\r\n", "\n").Split('\n');
        // a final newline doesn't make an extra empty line
        return lines.Length > 0 && lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    /// <summary>Edit script; null when the texts differ too much to diff quickly (caller falls back).</summary>
    public static List<Edit>? Compute(string[] a, string[] b, int maxD = 6000)
    {
        // common prefix / suffix first: most diffs are small changes in big files
        var pre = 0;
        while (pre < a.Length && pre < b.Length && a[pre] == b[pre]) pre++;
        var suf = 0;
        while (suf < a.Length - pre && suf < b.Length - pre && a[a.Length - 1 - suf] == b[b.Length - 1 - suf]) suf++;

        var result = new List<Edit>(Math.Max(a.Length, b.Length) + 8);
        for (var i = 0; i < pre; i++) result.Add(new Edit(DiffOp.Same, i, i));
        var middle = Myers(a, pre, a.Length - suf, b, pre, b.Length - suf, maxD);
        if (middle is null) return null;
        result.AddRange(middle);
        for (var i = suf; i > 0; i--) result.Add(new Edit(DiffOp.Same, a.Length - i, b.Length - i));
        return result;
    }

    private static List<Edit>? Myers(string[] a, int a0, int a1, string[] b, int b0, int b1, int maxD)
    {
        var n = a1 - a0;
        var m = b1 - b0;
        var edits = new List<Edit>();
        if (n == 0)
        {
            for (var j = 0; j < m; j++) edits.Add(new Edit(DiffOp.Added, -1, b0 + j));
            return edits;
        }
        if (m == 0)
        {
            for (var i = 0; i < n; i++) edits.Add(new Edit(DiffOp.Removed, a0 + i, -1));
            return edits;
        }

        var max = Math.Min(n + m, maxD);
        var offset = max + 1;
        var v = new int[2 * max + 3];
        var trace = new List<int[]>();
        var found = -1;
        for (var d = 0; d <= max; d++)
        {
            trace.Add((int[])v.Clone());
            for (var k = -d; k <= d; k += 2)
            {
                int x;
                if (k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1])) x = v[offset + k + 1];
                else x = v[offset + k - 1] + 1;
                var y = x - k;
                while (x < n && y < m && a[a0 + x] == b[b0 + y])
                {
                    x++;
                    y++;
                }
                v[offset + k] = x;
                if (x >= n && y >= m)
                {
                    found = d;
                    break;
                }
            }
            if (found >= 0) break;
        }
        if (found < 0) return null;

        // walk the trace back to build the script
        var back = new List<Edit>();
        int cx = n, cy = m;
        for (var d = found; d > 0; d--)
        {
            var vv = trace[d];
            var k = cx - cy;
            int prevK = (k == -d || (k != d && vv[offset + k - 1] < vv[offset + k + 1])) ? k + 1 : k - 1;
            var prevX = vv[offset + prevK];
            var prevY = prevX - prevK;
            while (cx > prevX && cy > prevY)
            {
                cx--;
                cy--;
                back.Add(new Edit(DiffOp.Same, a0 + cx, b0 + cy));
            }
            if (cx == prevX) back.Add(new Edit(DiffOp.Added, -1, b0 + --cy));
            else back.Add(new Edit(DiffOp.Removed, a0 + --cx, -1));
        }
        while (cx > 0 && cy > 0)
        {
            cx--;
            cy--;
            back.Add(new Edit(DiffOp.Same, a0 + cx, b0 + cy));
        }
        back.Reverse();
        return back;
    }
}
