using System.Diagnostics;
using System.Text;

namespace AssetsCraft.Core.Git;

/// <summary>Result of one git command.</summary>
public sealed record GitResult(bool Ok, string Output, string Error)
{
    /// <summary>The most useful line to show the user when it failed.</summary>
    public string Message => (Error.Length > 0 ? Error : Output).Trim() is { Length: > 0 } m
        ? m.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && !l.StartsWith("hint:")) ?? m
        : Ok ? "ok" : "git falhou";
}

/// <summary>One changed file. Index/WorkTree are porcelain letters ('.' = unchanged, 'M', 'A', 'D', 'R', '?' …).</summary>
public sealed record GitChange(string Path, char Index, char WorkTree, bool Untracked, string? OriginalPath = null)
{
    public bool IsStaged => !Untracked && Index != '.';
    public bool IsConflict { get; init; }

    /// <summary>Single letter for the list: M, A, D, R, U (untracked), ! (conflict).</summary>
    public char Letter => IsConflict ? '!' : Untracked ? 'U'
        : WorkTree != '.' ? WorkTree : Index;
}

public sealed record GitStatus(
    string? Branch, string? Upstream, int Ahead, int Behind, bool Detached, IReadOnlyList<GitChange> Changes)
{
    public bool IsClean => Changes.Count == 0;
}

public sealed record GitCommit(string Hash, string ShortHash, string Author, string When, string Subject);

/// <summary>Commit of the history list: parents for the graph, refs for the badges ("HEAD -> main, origin/main, tag: v1").</summary>
public sealed record GitLogEntry(string Hash, string ShortHash, IReadOnlyList<string> Parents, string Author, string When, string Date,
    IReadOnlyList<string> Refs, string Subject)
{
    public bool IsMerge => Parents.Count > 1;
}

/// <summary>A file changed by a commit (status letter A/M/D/R…, path, old path for renames).</summary>
public sealed record GitCommitFile(char Status, string Path, string? OldPath);

public sealed record GitCommitDetails(string Hash, string Author, string Email, string Date, string Message,
    IReadOnlyList<string> Parents, IReadOnlyList<GitCommitFile> Files);

public sealed record GitBranchInfo(string Name, bool IsRemote, bool IsCurrent, string? Upstream, string? Track);

/// <summary>
/// Async wrappers over the git CLI for one repository (any folder inside it). Every command runs without a shell,
/// with a timeout. Nothing destructive runs unless the caller asks for that specific command (discard, checkout).
/// </summary>
public sealed class GitService
{
    private readonly string _folder;
    private string? _root;

    public GitService(string folder) => _folder = folder;

    /// <summary>Folder the commands run in (the game folder).</summary>
    public string Folder => _folder;

    /// <summary>Top-level folder of the repository (null when the folder is not in one).</summary>
    public async Task<string?> GetRootAsync()
    {
        if (_root is not null) return _root;
        var r = await RunAsync(_folder, TimeSpan.FromSeconds(10), "rev-parse", "--show-toplevel");
        return _root = r.Ok ? r.Output.Trim() : null;
    }

    public async Task<bool> IsRepoAsync() => await GetRootAsync() is not null;

    private async Task<GitResult> GitAsync(TimeSpan timeout, params string[] args)
    {
        var root = await GetRootAsync();
        if (root is null) return new GitResult(false, "", "Esta pasta não é um repositório git.");
        return await RunAsync(root, timeout, args);
    }

    private Task<GitResult> GitAsync(params string[] args) => GitAsync(TimeSpan.FromSeconds(30), args);

    public async Task<GitStatus?> GetStatusAsync()
    {
        var r = await GitAsync("status", "--porcelain=v2", "--branch", "--untracked-files=all", "-z");
        if (!r.Ok) return null;
        string? branch = null, upstream = null;
        int ahead = 0, behind = 0;
        var detached = false;
        var changes = new List<GitChange>();
        var parts = r.Output.Split('\0');
        for (var i = 0; i < parts.Length; i++)
        {
            var e = parts[i];
            if (e.Length == 0) continue;
            if (e.StartsWith("# branch.head "))
            {
                branch = e[14..];
                if (branch == "(detached)") { detached = true; branch = null; }
            }
            else if (e.StartsWith("# branch.upstream ")) upstream = e[18..];
            else if (e.StartsWith("# branch.ab "))
            {
                foreach (var t in e[12..].Split(' '))
                {
                    if (t.StartsWith('+') && int.TryParse(t[1..], out var a)) ahead = a;
                    else if (t.StartsWith('-') && int.TryParse(t[1..], out var b)) behind = b;
                }
            }
            else if (e.StartsWith("1 "))
            {
                // 1 XY sub mH mI mW hH hI path
                var f = e.Split(' ', 9);
                if (f.Length == 9) changes.Add(new GitChange(f[8], f[1][0], f[1][1], false));
            }
            else if (e.StartsWith("2 "))
            {
                // 2 XY sub mH mI mW hH hI Xscore path \0 origPath
                var f = e.Split(' ', 10);
                var orig = i + 1 < parts.Length ? parts[++i] : null;
                if (f.Length == 10) changes.Add(new GitChange(f[9], f[1][0], f[1][1], false, orig));
            }
            else if (e.StartsWith("u "))
            {
                var f = e.Split(' ', 11);
                if (f.Length == 11) changes.Add(new GitChange(f[10], f[1][0], f[1][1], false) { IsConflict = true });
            }
            else if (e.StartsWith("? ")) changes.Add(new GitChange(e[2..], '?', '?', true));
        }
        return new GitStatus(branch, upstream, ahead, behind, detached, changes);
    }

    /// <summary>Diff of one file: staged (index vs HEAD) or work tree (vs index). Untracked files show as all added.</summary>
    public async Task<string> DiffAsync(string path, bool staged = false)
    {
        var root = await GetRootAsync();
        if (root is null) return "";
        var full = Path.Combine(root, path);
        var tracked = await GitAsync("ls-files", "--error-unmatch", "--", path);
        if (!tracked.Ok)
        {
            // untracked: no index entry yet, compare with nothing (exit code 1 = differences, that's expected)
            var r = await RunAsync(root, TimeSpan.FromSeconds(30), "diff", "--no-color", "--no-index", "--", "/dev/null", path);
            if (r.Output.Length > 0) return r.Output;
            return File.Exists(full) ? "(arquivo novo, binário ou vazio)" : "";
        }
        var args = new List<string> { "diff", "--no-color" };
        if (staged) args.Add("--cached");
        args.AddRange(["--", path]);
        var d = await GitAsync([.. args]);
        if (d.Output.Length == 0 && !staged)
        {
            // change only in the index (already staged)
            var c = await GitAsync("diff", "--no-color", "--cached", "--", path);
            return c.Output;
        }
        return d.Output;
    }

    public async Task<IReadOnlyList<GitCommit>> LogAsync(int count = 50)
    {
        var r = await GitAsync("log", $"-n{count}", "--date=relative", "--pretty=format:%H%x1f%h%x1f%an%x1f%ad%x1f%s");
        if (!r.Ok) return [];
        return r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('\x1f'))
            .Where(f => f.Length >= 5)
            .Select(f => new GitCommit(f[0], f[1], f[2], f[3], f[4]))
            .ToList();
    }

    /// <summary>Local branches and the current one.</summary>
    public async Task<(IReadOnlyList<string> Branches, string? Current)> BranchesAsync()
    {
        var r = await GitAsync("branch", "--format=%(HEAD)%(refname:short)");
        if (!r.Ok) return ([], null);
        var list = new List<string>();
        string? current = null;
        foreach (var l in r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = l[1..].Trim();
            if (name.StartsWith('(')) continue; // "(HEAD detached at …)"
            list.Add(name);
            if (l[0] == '*') current = name;
        }
        return (list, current);
    }

    public Task<GitResult> StageAsync(IEnumerable<string> paths) => GitAsync(["add", "-A", "--", .. paths]);

    public Task<GitResult> UnstageAsync(IEnumerable<string> paths) => GitAsync(["restore", "--staged", "--", .. paths]);

    /// <summary>
    /// Commits. With paths: only those files go in the commit (they're added first, so new and deleted files count;
    /// anything else already staged is left staged for later). Without paths: everything that changed.
    /// </summary>
    public async Task<GitResult> CommitAsync(string message, IReadOnlyCollection<string>? paths = null)
    {
        if (string.IsNullOrWhiteSpace(message)) return new GitResult(false, "", "Escreva a mensagem do commit.");
        if (paths is { Count: 0 }) return new GitResult(false, "", "Nenhum arquivo marcado.");
        if (paths is null)
        {
            var all = await GitAsync("add", "-A");
            if (!all.Ok) return all;
            return await GitAsync("commit", "-m", message);
        }
        var add = await StageAsync(paths);
        if (!add.Ok) return add;
        // "--" pathspec: commit just these, even if other files are staged
        return await GitAsync(TimeSpan.FromSeconds(60), ["commit", "-m", message, "--", .. paths]);
    }

    public async Task<GitResult> PushAsync()
    {
        var st = await GetStatusAsync();
        if (st?.Branch is not { } branch) return new GitResult(false, "", "Sem branch atual (HEAD destacado).");
        return st.Upstream is null
            ? await GitAsync(TimeSpan.FromMinutes(3), "push", "-u", "origin", branch)
            : await GitAsync(TimeSpan.FromMinutes(3), "push");
    }

    public Task<GitResult> PullAsync() => GitAsync(TimeSpan.FromMinutes(3), "pull", "--ff-only");

    public Task<GitResult> FetchAsync() => GitAsync(TimeSpan.FromMinutes(3), "fetch", "--prune");

    /// <summary>Switches branch. The caller makes sure the work tree is clean first.</summary>
    public Task<GitResult> CheckoutAsync(string branch) => GitAsync("switch", branch);

    /// <summary>Throws away the change of one file (restores it, or deletes it when untracked). The caller confirms.</summary>
    public async Task<GitResult> DiscardAsync(GitChange change)
    {
        if (change.Untracked)
        {
            var root = await GetRootAsync();
            if (root is null) return new GitResult(false, "", "Sem repositório.");
            try
            {
                var full = Path.GetFullPath(Path.Combine(root, change.Path));
                if (!full.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar)) return new GitResult(false, "", "Caminho fora do repositório.");
                if (File.Exists(full)) File.Delete(full);
                return new GitResult(true, "", "");
            }
            catch (Exception ex)
            {
                return new GitResult(false, "", ex.Message);
            }
        }
        if (change.Index == 'A') return await GitAsync("rm", "-f", "--cached", "--", change.Path) is { Ok: true } rm
            ? await DeleteFileAsync(change.Path) : new GitResult(false, "", "Não foi possível descartar.");
        return await GitAsync("restore", "--staged", "--worktree", "--source=HEAD", "--", change.Path);
    }

    private async Task<GitResult> DeleteFileAsync(string path)
    {
        var root = await GetRootAsync();
        try
        {
            var full = Path.Combine(root!, path);
            if (File.Exists(full)) File.Delete(full);
            return new GitResult(true, "", "");
        }
        catch (Exception ex)
        {
            return new GitResult(false, "", ex.Message);
        }
    }

    // ------------------------------------------------------------------ history, branches, commits (Visual Studio windows)

    private const string LogFormat = "--pretty=format:%H%x1f%h%x1f%P%x1f%an%x1f%ar%x1f%ad%x1f%D%x1f%s%x1e";

    private static IReadOnlyList<GitLogEntry> ParseLog(string output) =>
        output.Split('\x1e', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim('\n', '\r').Split('\x1f'))
            .Where(f => f.Length >= 8)
            .Select(f => new GitLogEntry(f[0], f[1], f[2].Split(' ', StringSplitOptions.RemoveEmptyEntries), f[3], f[4], f[5],
                f[6].Split(", ", StringSplitOptions.RemoveEmptyEntries), f[7]))
            .ToList();

    /// <summary>History of a revision (branch name, "HEAD", "HEAD..@{u}"…), optionally of one file.</summary>
    public async Task<IReadOnlyList<GitLogEntry>> LogGraphAsync(string? revision = null, int count = 300, string? path = null)
    {
        var args = new List<string> { "log", $"-n{count}", "--date=format:%d/%m/%Y %H:%M", LogFormat };
        if (revision is not null) args.Add(revision);
        if (path is not null) args.AddRange(["--", path]);
        var r = await GitAsync(TimeSpan.FromSeconds(30), [.. args]);
        return r.Ok ? ParseLog(r.Output) : [];
    }

    /// <summary>Commits on the upstream not here (De Entrada) — empty without upstream.</summary>
    public Task<IReadOnlyList<GitLogEntry>> IncomingAsync() => LogGraphAsync("HEAD..@{u}", 100);

    /// <summary>Commits here not on the upstream (De Saída).</summary>
    public Task<IReadOnlyList<GitLogEntry>> OutgoingAsync() => LogGraphAsync("@{u}..HEAD", 100);

    public async Task<GitCommitDetails?> ShowCommitAsync(string hash)
    {
        var head = await GitAsync("show", "-s", "--date=format:%d/%m/%Y %H:%M:%S", "--format=%H%x1f%an%x1f%ae%x1f%ad%x1f%P%x1f%B", hash);
        if (!head.Ok) return null;
        var f = head.Output.Split('\x1f', 6);
        if (f.Length < 6) return null;
        var parents = f[4].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var files = new List<GitCommitFile>();
        var args = parents.Length == 0
            ? new[] { "diff-tree", "--root", "--no-commit-id", "--name-status", "-r", "-M", "-z", hash }
            : new[] { "diff-tree", "--no-commit-id", "--name-status", "-r", "-M", "-z", parents[0], hash };
        var d = await GitAsync(args);
        if (d.Ok)
        {
            var parts = d.Output.Split('\0');
            for (var i = 0; i + 1 < parts.Length; i++)
            {
                var st = parts[i];
                if (st.Length == 0) continue;
                if (st[0] is 'R' or 'C' && i + 2 < parts.Length)
                {
                    files.Add(new GitCommitFile(st[0], parts[i + 2], parts[i + 1]));
                    i += 2;
                }
                else
                {
                    files.Add(new GitCommitFile(st[0], parts[i + 1], null));
                    i++;
                }
            }
        }
        return new GitCommitDetails(f[0], f[1], f[2], f[3], f[5].Trim(), parents, files);
    }

    /// <summary>Local and remote branches (remote "origin/HEAD" aliases left out).</summary>
    public async Task<IReadOnlyList<GitBranchInfo>> AllBranchesAsync()
    {
        var r = await GitAsync("for-each-ref", "--format=%(HEAD)%1f%(refname)%1f%(refname:short)%1f%(upstream:short)%1f%(upstream:track)",
            "refs/heads", "refs/remotes");
        if (!r.Ok) return [];
        var list = new List<GitBranchInfo>();
        foreach (var l in r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = l.Split('\x1f');
            if (f.Length < 5) continue;
            var remote = f[1].StartsWith("refs/remotes/");
            if (remote && f[1].EndsWith("/HEAD")) continue;
            if (remote && !f[2].Contains('/')) continue; // bare remote alias
            list.Add(new GitBranchInfo(f[2], remote, f[0] == "*", f[3].Length > 0 ? f[3] : null, f[4].Length > 0 ? f[4] : null));
        }
        return list;
    }

    /// <summary>New branch from <paramref name="from"/> (or HEAD), switching to it when asked.</summary>
    public Task<GitResult> CreateBranchAsync(string name, string? from = null, bool checkout = true)
    {
        var args = checkout ? new List<string> { "switch", "-c", name } : ["branch", name];
        if (from is not null) args.Add(from);
        return GitAsync([.. args]);
    }

    /// <summary>Deletes a local branch only if it is merged (git branch -d).</summary>
    public Task<GitResult> DeleteBranchAsync(string name) => GitAsync("branch", "-d", name);

    /// <summary>Merges a branch into the current one.</summary>
    public Task<GitResult> MergeAsync(string branch) => GitAsync(TimeSpan.FromMinutes(2), "merge", "--no-edit", branch);

    /// <summary>Checks out a remote branch as a local tracking branch ("origin/x" → x).</summary>
    public Task<GitResult> CheckoutRemoteAsync(string remoteBranch)
    {
        var local = remoteBranch[(remoteBranch.IndexOf('/') + 1)..];
        return GitAsync("switch", "--track", "-c", local, remoteBranch);
    }

    /// <summary>Commits what is staged (Confirmar Preparados), or everything when <paramref name="all"/> (Confirmar Tudo).</summary>
    public async Task<GitResult> CommitIndexAsync(string message, bool all, bool amend)
    {
        if (string.IsNullOrWhiteSpace(message) && !amend) return new GitResult(false, "", "Escreva a mensagem do commit.");
        if (all)
        {
            var add = await GitAsync("add", "-A");
            if (!add.Ok) return add;
        }
        var args = new List<string> { "commit" };
        if (amend) args.Add("--amend");
        if (string.IsNullOrWhiteSpace(message)) args.Add("--no-edit");
        else args.AddRange(["-m", message]);
        return await GitAsync(TimeSpan.FromSeconds(60), [.. args]);
    }

    /// <summary>Message of the last commit (to fill the box when "Alterar" is ticked).</summary>
    public async Task<string> LastMessageAsync()
    {
        var r = await GitAsync("log", "-1", "--format=%B");
        return r.Ok ? r.Output.Trim() : "";
    }

    /// <summary>Pull (fast-forward only) then push.</summary>
    public async Task<GitResult> SyncAsync()
    {
        var st = await GetStatusAsync();
        if (st?.Upstream is not null)
        {
            var pull = await PullAsync();
            if (!pull.Ok) return pull;
        }
        return await PushAsync();
    }

    public Task<GitResult> StashAsync() => GitAsync("stash", "push", "-u", "-m", "Tecelume: stash tudo");

    public Task<GitResult> StashPopAsync() => GitAsync("stash", "pop");

    public async Task<int> StashCountAsync()
    {
        var r = await GitAsync("stash", "list");
        return r.Ok ? r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length : 0;
    }

    /// <summary>
    /// Text of a file at a revision: "HEAD", a commit hash, "" = the index (staged version). Null when it doesn't
    /// exist there; <c>binary</c> true when it has NUL bytes.
    /// </summary>
    public async Task<(string? Text, bool Binary)> FileAtRevisionAsync(string rev, string path)
    {
        var r = await GitAsync("show", $"{rev}:{path.Replace('\\', '/')}");
        if (!r.Ok) return (null, false);
        return r.Output.Contains('\0') ? (null, true) : (r.Output, false);
    }

    /// <summary>Folder of the repository (for full paths of the changes).</summary>
    public Task<string?> RootAsync() => GetRootAsync();

    // ------------------------------------------------------------------ process

    private static async Task<GitResult> RunAsync(string workDir, TimeSpan timeout, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = workDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        // never block on a credential/editor prompt
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_EDITOR"] = "true";
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return new GitResult(false, "", "git não encontrado");
            p.StandardInput.Close();
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeout);
            try
            {
                await p.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { /* already gone */ }
                return new GitResult(false, "", $"git {args.FirstOrDefault()} demorou demais e foi cancelado.");
            }
            var output = await outTask;
            var error = await errTask;
            // git diff --no-index exits 1 when there are differences
            var ok = p.ExitCode == 0 || (args.Contains("--no-index") && p.ExitCode == 1);
            return new GitResult(ok, output, error);
        }
        catch (Exception ex)
        {
            return new GitResult(false, "", ex.Message);
        }
    }
}
