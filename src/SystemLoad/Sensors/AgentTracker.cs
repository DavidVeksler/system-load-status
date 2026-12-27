
namespace SystemLoad.Sensors;

public enum AgentState
{
    /// <summary>The agent reports that it is working.</summary>
    Working,
    /// <summary>The agent is waiting for the user, but something it started is using the CPU.</summary>
    JobsRunning,
    /// <summary>The app reports no status; its load says it is busy.</summary>
    Active,
    Idle,
    /// <summary>The agent has exited and left processes behind.</summary>
    Ended,
    Unattributed,
}

/// <summary>An agent with everything it launched. Total carries the sums in the process table's own shape.</summary>
public sealed record AgentGroup(string Key, string Title, string Kind, string Folder, AgentState State,
    TimeSpan? Running, double RecentCpu, ProcReading Total, ProcReading[] Processes);

public sealed record AgentReading(AgentGroup[] Agents, AgentGroup? Unattributed);

/// <summary>
/// Decides which agent each process belongs to. The rules and their evidence are in docs/agents.md. A process has exactly
/// one owner, the nearest agent above it, so group totals never overlap.
/// </summary>
internal sealed class AgentTracker
{
    /// <summary>CPU, as a share of the machine, above which an agent or its jobs count as busy: a sixth of a thread.</summary>
    private const double BusyCpu = 0.5;
    private const string UnattributedKey = "?";

    /// <summary>Executables that are agents. PathPart tells apart products that share a file name.</summary>
    private sealed record Kind(string Family, string Label, string Exe, string PathPart = "");
    private static readonly Kind[] Kinds =
    [
        new("claude", "Claude desktop", "claude", @"\WindowsApps\"), new("claude", "Claude Code", "claude"),
        new("codex", "ChatGPT and Codex", "ChatGPT", "OpenAI.Codex"), new("codex", "Codex", "codex"),
        new("chatgpt", "ChatGPT Classic", "ChatGPT Classic"), new("chatgpt", "ChatGPT desktop", "ChatGPT"),
        new("copilot", "GitHub Copilot", "github", "GitHub Copilot"), new("copilot", "GitHub Copilot", "copilot-runtime"),
        new("copilot", "GitHub Copilot", "copilot"), new("mscopilot", "Microsoft Copilot", "copilotapp"),
        new("cursor", "Cursor", "Cursor"), new("cursor", "Cursor", "cursor-agent"), new("windsurf", "Windsurf", "Windsurf"),
        new("gemini", "Gemini", "gemini"), new("opencode", "OpenCode", "opencode"),
    ];

    /// <summary>One process. Parent links keep exited ancestors reachable for as long as a descendant runs.</summary>
    private sealed class Node(int pid, long created, string name)
    {
        public readonly int Pid = pid;
        public readonly long Created = created;
        public readonly string Name = name;
        public Node? Parent;
        public Kind? Kind;
        /// <summary>Owner proven by the process itself rather than by its parent.</summary>
        public Owner? Proven;
        public int ConsoleHost;
        /// <summary>Working folder, for agents that run in a console.</summary>
        public string Folder = "";
        public Owner? Owner;
        public long OwnerPass = -1;
    }

    private sealed class Owner(string key, string family)
    {
        public readonly string Key = key, Family = family;
        public bool IsSession => Key.StartsWith("session:");
        public string Title = "", Label = "", Folder = "";
        public Node? Process;
        /// <summary>Averages that settle in about five seconds: everything, and only what decides the status.</summary>
        public double RecentCpu, RecentJobs;
        public long SeenTick;
    }

    private readonly ClaudeSessions _sessions = new();
    private readonly MarkerReader _markers = new();
    private readonly Dictionary<string, Owner> _owners = [];
    private readonly Owner _unattributed = new(UnattributedKey, "") { Title = "Unattributed" };
    private Dictionary<int, Node> _nodes = [];
    private long _tick;
    /// <summary>Find caches owners for one pass. A new pass starts whenever parents or proofs have changed.</summary>
    private long _pass;

    public AgentReading Read(ProcReading[] processes)
    {
        _tick++;
        _sessions.Refresh();
        var before = _nodes;
        var nodes = new Dictionary<int, Node>(processes.Length);
        var added = new List<(Node Node, int ParentPid)>();
        foreach (var p in processes)
        {
            if (before.TryGetValue(p.Pid, out var node) && node.Created == p.Created) nodes[p.Pid] = node;
            else
            {
                nodes[p.Pid] = node = new(p.Pid, p.Created, p.Name) { Kind = Classify(p) };
                added.Add((node, p.ParentPid));
            }
        }
        _nodes = nodes;
        _pass++;
        var orphans = new List<Node>();
        foreach (var (node, parentPid) in added)
        {
            // A PID can be reused, so a parent must be older than its child. A parent that exited since the last sample still counts.
            node.Parent = Older(nodes, parentPid, node) ?? Older(before, parentPid, node);
            if (node.Kind is not null)
            {
                var m = _markers.Read(node.Pid);
                (node.ConsoleHost, node.Folder) = (m.ConsoleHost, m.ConsoleProgram ? m.Folder : "");
            }
            else if (node.Parent is null) orphans.Add(node);
            // The desktop app starts some work on behalf of a session. The process then names the session.
            else if (Find(node.Parent) is { Family: "claude", IsSession: false } app && app.Process == node.Parent)
                node.Proven = Session(_markers.Read(node.Pid));
        }
        // Console hosts first: other orphans are traced through them.
        foreach (var node in orphans.OrderByDescending(IsConsoleHost))
        {
            Prove(node);
            _pass++;
        }

        var groups = new Dictionary<Owner, List<ProcReading>>();
        foreach (var p in processes)
            if (Find(nodes[p.Pid]) is { } owner)
            {
                if (!groups.TryGetValue(owner, out var list)) groups[owner] = list = [];
                list.Add(p);
            }
        var agents = groups.Where(g => g.Key != _unattributed).Select(g => Group(g.Key, g.Value)).ToArray();
        foreach (var stale in _owners.Values.Where(o => _tick - o.SeenTick > 60).ToArray()) _owners.Remove(stale.Key);
        return new(agents, groups.TryGetValue(_unattributed, out var rest) ? Group(_unattributed, rest) : null);
    }

    private static Node? Older(Dictionary<int, Node> nodes, int pid, Node child) =>
        pid != 0 && nodes.TryGetValue(pid, out var parent) && parent != child && parent.Created <= child.Created ? parent : null;

    private static Kind? Classify(ProcReading p)
    {
        string? path = null;
        foreach (var kind in Kinds)
            if (kind.Exe.Equals(p.Name, StringComparison.OrdinalIgnoreCase)
                && (kind.PathPart == "" || (path ??= MarkerReader.ImagePath(p.Pid)).Contains(kind.PathPart, StringComparison.OrdinalIgnoreCase)))
                return kind;
        return null;
    }

    /// <summary>Finds an owner for a process whose parent is gone, from what the process itself carries.</summary>
    private void Prove(Node node)
    {
        var m = _markers.Read(node.Pid);
        node.ConsoleHost = m.ConsoleHost;
        var claims = (m.ClaudeSession != "" ? 1 : 0) + (m.Codex ? 1 : 0) + (m.Copilot ? 1 : 0);
        if (claims == 1)
        {
            // Codex and Copilot name no process, so their marker is only proof while one copy runs.
            node.Proven = Session(m) ?? Only(m.Codex ? "codex" : "copilot") ?? _unattributed;
            return;
        }
        if (claims > 1) // one agent started another, and the variables do not say which is nearer
        {
            node.Proven = _unattributed;
            return;
        }
        // MSYS tools (bash, sleep, tail) start each other with a stripped environment, but they stay on the console
        // that the agent's shell opened. Its host process leads back to that shell.
        if (Older(_nodes, m.ConsoleHost, node) is { } host && IsConsoleHost(host)
            && !_nodes.Values.Any(n => n.Kind is not null && n.ConsoleHost == host.Pid && Find(n) != Find(host)))
            node.Parent = host;
        else if (m.ConsoleProgram || IsConsoleHost(node)) node.Proven = _unattributed;
    }

    private static bool IsConsoleHost(Node n) => n.Name is "conhost" or "OpenConsole";

    private Owner? Session(Markers m)
    {
        if (m.ClaudeSession == "") return null;
        var owner = Get("session:" + m.ClaudeSession, "claude");
        if (owner.Title == "" && !_sessions.ById.ContainsKey(m.ClaudeSession)) (owner.Title, owner.Folder) = ClaudeSessions.Ended(m.ClaudeHost);
        return owner;
    }

    private Owner? Only(string family)
    {
        var running = _nodes.Values.Where(n => n.Kind?.Family == family).Select(Find).Distinct().Take(2).ToArray();
        return running.Length == 1 ? running[0] : null;
    }

    private Owner Get(string key, string family)
    {
        if (!_owners.TryGetValue(key, out var owner)) _owners[key] = owner = new(key, family);
        owner.SeenTick = _tick;
        return owner;
    }

    /// <summary>The nearest agent at or above a process, or null when no agent started it.</summary>
    private Owner? Find(Node node)
    {
        if (node.OwnerPass == _pass) return node.Owner;
        node.OwnerPass = _pass;
        node.Owner = null;
        Owner? owner;
        if (node.Kind?.Family == "claude" && _sessions.ByProcess.TryGetValue((node.Pid, node.Created), out var s))
        {
            owner = Get("session:" + s.Id, "claude");
            // A resumed session has a new process; jobs left by the old one must not bring the old one back.
            if (owner.Process is null || _nodes.GetValueOrDefault(node.Pid) == node) owner.Process = node;
            node.Proven = owner; // still known after the session file is deleted
        }
        else owner = node.Proven ?? (node.Parent is { } parent ? Find(parent) : null);
        // An agent's own helper processes share its family. A different family is a nested agent with its own row.
        if (node.Kind is { } kind && owner?.Family != kind.Family)
        {
            owner = Get($"{kind.Family}:{node.Pid}:{node.Created}", kind.Family);
            (owner.Process, owner.Label) = (node, kind.Label);
        }
        if (owner is not null) owner.SeenTick = _tick;
        return node.Owner = owner;
    }

    private AgentGroup Group(Owner owner, List<ProcReading> list)
    {
        double Sum(Func<ProcReading, double> value) => list.Sum(value);
        var cpu = Sum(p => p.Cpu);
        // GPU load follows the process table's "Group by name" rule: busiest engines added up, at most 100%.
        var total = new ProcReading(0, "", "", cpu, [Math.Min(100, Sum(p => p.Gpu[0])), Math.Min(100, Sum(p => p.Gpu[1]))],
            [Sum(p => p.Vram[0]), Sum(p => p.Vram[1])], Sum(p => p.Ram), Sum(p => p.IoBps));
        var alive = owner.Process is { } n && _nodes.TryGetValue(n.Pid, out var now) && now == n;
        var session = owner.IsSession ? _sessions.ById.GetValueOrDefault(owner.Key[8..]) : null;
        if (session is not null && session.Title != "") (owner.Title, owner.Folder) = (session.Title, session.Folder);
        // For a session, only its jobs decide between idle and jobs running; the agent's own housekeeping does not.
        var load = owner.IsSession ? cpu - list.Where(p => p.Pid == owner.Process?.Pid).Sum(p => p.Cpu) : cpu;
        owner.RecentCpu += (cpu - owner.RecentCpu) * 0.2;
        owner.RecentJobs += (load - owner.RecentJobs) * 0.2;
        var busy = owner.RecentJobs > BusyCpu;
        var state = owner == _unattributed ? AgentState.Unattributed
            : !alive ? AgentState.Ended
            : session is null ? busy ? AgentState.Active : AgentState.Idle
            : session.Status == "busy" ? AgentState.Working : busy ? AgentState.JobsRunning : AgentState.Idle;
        var kind = owner.IsSession ? "Claude Code" : owner.Label;
        var folder = owner.Folder != "" ? owner.Folder
            : owner.IsSession || owner.Process is null ? ""
            : owner.Process.Parent is { Name: "Code" } ? "in VS Code" : owner.Process.Folder;
        return new(owner.Key, owner.Title != "" ? owner.Title : owner.IsSession ? "Untitled session" : kind, kind, folder, state,
            alive ? DateTime.UtcNow - DateTime.FromFileTimeUtc(owner.Process!.Created) : null, owner.RecentCpu, total, [.. list]);
    }
}
