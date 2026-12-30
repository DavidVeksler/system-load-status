using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace SystemLoad.Sensors;

internal sealed record Worktree(string Repository, string Folder, string Branch, string Commit,
    bool Locked, string Status, string Changes = "—", string Tracking = "—", string? Upstream = null)
{
    public long? Bytes { get; init; }
    public bool Partial { get; init; }
    public string Size => Bytes is not { } b ? "—" : (Partial ? "≥ " : "") +
        (b >= 1L << 30 ? $"{b / 1073741824d:0.0} GB" : $"{Math.Ceiling(b / 1048576d):0} MB");
    public bool Primary { get; init; }
    public DateTime? DisplayDate => Primary ? LastCommit : LastActive;
    public string? HistoryTip => Primary ? StaleBranches : Base;
    public int? HistoryCount => Primary ? Stale : Unmerged;
    public int? Stale { get; init; }
    public string? StaleBranches { get; init; }
    public DateTime? LastCommit { get; init; }
    public DateTime? LastActive { get; init; }
    public int? Unmerged { get; init; }
    public string? Base { get; init; }
    public int? ChangeCount { get; init; }
    public (int Ahead, int Behind)? Divergence { get; init; }
    public string Name => Path.GetFileName(Folder);
    public string Label => Locked ? Status + " · Locked" : Status;
}

internal static class Worktrees
{
    public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Projects");

    public static async Task<(List<Worktree> Rows, int Failed)> RepositoriesAsync(
        CancellationToken token, IProgress<int> progress)
    {
        List<Worktree> rows = [];
        var cutoff = DateTime.Now.AddDays(-90);
        foreach (var folder in Directory.EnumerateDirectories(Root))
        {
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(Path.Combine(folder, ".git"))) continue;
            var row = new Worktree(Path.GetFileName(folder), folder, "—", "—", false, "Unavailable") { Primary = true };
            if (await Git(folder, token, "status", "--porcelain=v2", "--branch", "-z",
                    "--no-renames", "--untracked-files=normal") is { } status)
            {
                row = ParseStatus(row, status, primary: true);
                var refs = await Git(folder, token, "for-each-ref", "--format=%(HEAD)%(committerdate:unix) %(refname:short)", "refs/heads");
                if (refs != null)
                {
                    List<string> stale = [];
                    foreach (var line in refs.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var split = line.IndexOf(' ', 1);
                        if (split < 2 || !long.TryParse(line[1..split], out var stamp)) continue;
                        var date = DateTimeOffset.FromUnixTimeSeconds(stamp).LocalDateTime;
                        if (line[0] == '*') row = row with { LastCommit = date };
                        else if (date < cutoff) stale.Add(line[(split + 1)..].TrimEnd());
                    }
                    row = row with { Stale = stale.Count, StaleBranches = string.Join("\n", stale.Take(20)) };
                }
                if (row.LastCommit == null && row.Commit != "—" &&
                    long.TryParse(await Git(folder, token, "log", "-1", "--format=%ct"), out var time))
                    row = row with { LastCommit = DateTimeOffset.FromUnixTimeSeconds(time).LocalDateTime };
            }
            rows.Add(row);
            progress.Report(rows.Count);
        }
        return (rows.OrderBy(r => r.Status == "Clean").ThenBy(r => r.Repository).ToList(), 0);
    }

    public static async Task<(List<Worktree> Rows, int Failed)> ReadAsync(CancellationToken token)
    {
        List<Worktree> rows = [];
        int failed = 0;
        // Only launch Git for repositories with linked worktrees. Git knows about checkouts outside Projects.
        foreach (var repo in Directory.EnumerateDirectories(Root))
        {
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(Path.Combine(repo, ".git", "worktrees"))) continue;
            var list = await Git(repo, token, "worktree", "list", "--porcelain", "-z");
            if (string.IsNullOrEmpty(list)) { failed++; continue; }

            // The first record is the primary checkout.
            var records = list.Split("\0\0", StringSplitOptions.RemoveEmptyEntries);
            var primary = records[0].Split('\0');
            var baseline = primary.FirstOrDefault(x => x.StartsWith("HEAD "))?[5..];
            var branch = primary.FirstOrDefault(x => x.StartsWith("branch refs/heads/"))?["branch refs/heads/".Length..];
            foreach (var record in records.Skip(1))
            {
                var fields = record.Split('\0');
                var folder = Path.GetFullPath(fields[0]["worktree ".Length..]);
                string? Value(string prefix) => fields.FirstOrDefault(f => f.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
                var row = new Worktree(Path.GetFileName(repo), folder, Value("branch refs/heads/") ?? "Detached",
                    Value("HEAD ")?[..8] ?? "—", Value("locked") != null, "Unavailable");
                if (Value("prunable") != null) row = row with { Status = "Prunable" };
                else if (!File.Exists(Path.Combine(folder, ".git"))) row = row with { Status = "Missing" };
                else if (await Git(folder, token, "status", "--porcelain=v2", "--branch", "-z",
                             "--no-renames", "--untracked-files=all") is { } status)
                {
                    row = ParseStatus(row, status);
                    if (baseline is { Length: >= 8 } && Value("HEAD ") is { } head)
                    {
                        var count = await Git(repo, token, "rev-list", "--count", $"{baseline}..{head}");
                        if (int.TryParse(count, out int n))
                            row = row with { Unmerged = n, Base = $"Primary checkout · {branch ?? "Detached"} · {baseline[..8]}" };
                    }
                }
                rows.Add(row);
            }
        }
        return (rows.OrderBy(r => r.Status == "Clean").ThenBy(r => r.Repository).ThenBy(r => r.Name).ToList(), failed);
    }

    // Read the linked checkout's own metadata. A shared commit can predate the checkout by years.
    private static DateTime? Activity(string folder)
    {
        try
        {
            var pointer = File.ReadAllText(Path.Combine(folder, ".git")).TrimEnd();
            if (!pointer.StartsWith("gitdir: ", StringComparison.Ordinal)) return null;
            var dir = Path.GetFullPath(pointer[8..], folder);
            return new[] { "HEAD", "logs/HEAD", "index" }.Max(file => Modified(Path.Combine(dir, file)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static DateTime? Modified(string path)
    {
        try
        {
            var time = File.GetLastWriteTime(path);
            return time.Year > 1601 ? time : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    internal static Worktree ParseStatus(Worktree row, string output, bool primary = false)
    {
        int staged = 0, modified = 0, untracked = 0, conflicts = 0;
        string? upstream = null, counts = null;
        var active = primary ? null : Activity(row.Folder);
        int paths = 0;
        foreach (var line in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (primary && line.StartsWith("# branch.head "))
                row = row with { Branch = line[14..] == "(detached)" ? "Detached" : line[14..] };
            else if (primary && line.StartsWith("# branch.oid ") && line[13..] != "(initial)")
                row = row with { Commit = line.Substring(13, 8) };
            else if (line.StartsWith("# branch.upstream ")) upstream = line["# branch.upstream ".Length..];
            else if (line.StartsWith("# branch.ab ")) counts = line["# branch.ab ".Length..];
            else if (line[0] is '1' or 'u' or '?')
            {
                // With --no-renames, each NUL-delimited entry has one path, which can contain spaces.
                if (!primary)
                {
                    var skip = line[0] switch { '1' => 8, 'u' => 10, _ => 1 };
                    int start = 0;
                    for (int i = 0; i < skip; i++) start = line.IndexOf(' ', start) + 1;
                    if (Modified(Path.Combine(row.Folder, line[start..])) is { } time && (active == null || time > active))
                        active = time;
                }
                paths++;
                if (line[0] == 'u') conflicts++;
                else if (line[0] == '?') untracked++;
                else
                {
                    if (line[2] != '.') staged++;
                    if (line[3] != '.') modified++;
                }
            }
        }
        List<string> changes = [];
        if (conflicts > 0) changes.Add($"{conflicts} unmerged");
        if (staged > 0) changes.Add($"{staged} staged");
        if (modified > 0) changes.Add($"{modified} unstaged");
        if (untracked > 0) changes.Add($"{untracked} new");
        return row with
        {
            Status = conflicts > 0 ? "Conflict" : changes.Count > 0 ? "Changed" : "Clean",
            Changes = changes.Count == 0 ? "—" : string.Join(" · ", changes),
            LastActive = active,
            ChangeCount = paths,
            Upstream = upstream,
            Divergence = counts?.Split(' ') is [var a, var b] && int.TryParse(a, out int ahead) && int.TryParse(b, out int behind)
                ? (ahead, -behind) : null,
            Tracking = counts == "+0 -0" ? "In sync" : counts ?? (upstream == null ? "—" : "Unknown")
        };
    }

    private static async Task<string?> Git(string folder, CancellationToken token, params string[] args)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo("git.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8, ArgumentList = { "--no-optional-locks", "--no-lazy-fetch", "-c", "core.fsmonitor=false", "-C", folder },
            Environment = { ["GIT_TERMINAL_PROMPT"] = "0" }
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0 ? output : null;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            token.ThrowIfCancellationRequested();
            return null;
        }
    }
}
