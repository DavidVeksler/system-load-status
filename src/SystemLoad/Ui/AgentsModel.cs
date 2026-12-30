using System.Collections.ObjectModel;
using System.Windows.Media;
using SystemLoad.Sensors;

namespace SystemLoad.Ui;

/// <summary>One line of the Agents pane: an agent, or one of its processes when the agent is expanded.</summary>
public sealed class AgentLine : Observable
{
    private string _icon = "", _state = "", _count = "", _time = "", _title = "", _note = "", _tip = "";
    private Brush _dot = Brushes.Transparent, _ink = Palette.Ink;
    private bool _isAgent = true;
    /// <summary>The agent this line belongs to.</summary>
    public string Key { get; set; } = "";
    public ProcRow Cells { get; } = new();
    public string Icon { get => _icon; set => Set(ref _icon, value); }
    public string State { get => _state; set => Set(ref _state, value); }
    public string Count { get => _count; set => Set(ref _count, value); }
    public string Time { get => _time; set => Set(ref _time, value); }
    public string Title { get => _title; set => Set(ref _title, value); }
    public string Note { get => _note; set => Set(ref _note, value); }
    public string Tip { get => _tip; set => Set(ref _tip, value); }
    public Brush Dot { get => _dot; set => Set(ref _dot, value); }
    public Brush Ink { get => _ink; set => Set(ref _ink, value); }
    public bool IsAgent { get => _isAgent; set => Set(ref _isAgent, value); }
}

public sealed class AgentsModel : Observable
{
    private const int MaxChildren = 8;
    private readonly HashSet<string> _expanded = [];
    private Snapshot? _last;
    private string _summary = "", _excluded = "", _tip = "";
    private bool _visible, _showExcluded;

    public Stat Cpu { get; } = new("CPU", Palette.Cpu);
    public Stat Radeon { get; } = new("R9700", Palette.Radeon);
    public Stat RadeonVram { get; } = new("R9700 VRAM", Palette.Radeon);
    public Stat GeForce { get; } = new("RTX 3060", Palette.GeForce);
    public Stat GeForceVram { get; } = new("RTX 3060 VRAM", Palette.GeForce);
    public Stat Ram { get; } = new("RAM", Palette.Neutral);
    public Stat[] Totals => [Cpu, Radeon, RadeonVram, GeForce, GeForceVram, Ram];
    public SortColumn[] Columns { get; }
    public ObservableCollection<AgentLine> Lines { get; } = [];
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    public string SummaryTip { get => _tip; private set => Set(ref _tip, value); }
    public string Excluded { get => _excluded; private set => Set(ref _excluded, value); }
    /// <summary>The line about WSL takes a row's height, so it appears only while WSL is a real part of the load.</summary>
    public bool ShowExcluded { get => _showExcluded; private set => Set(ref _showExcluded, value); }

    /// <summary>Set by the pane. A hidden pane costs nothing to update.</summary>
    public bool Visible { get => _visible; set { _visible = value; Refresh(); } }

    public TableSort Sort { get; }
    public AgentsModel()
    {
        Sort = new(Refresh);
        Columns = MainViewModel.NewColumns(Sort);
        Sort.Select("Cpu");
    }

    public void Toggle(string key)
    {
        if (!_expanded.Remove(key)) _expanded.Add(key);
        Refresh();
    }

    public void Update(Snapshot s)
    {
        _last = s;
        Refresh();
    }

    private void Refresh()
    {
        if (!_visible || _last is not { Agents: { } reading } s) return;
        var agents = reading.Agents;
        double Sum(Func<ProcReading, double> value) => agents.Sum(a => value(a.Total));
        double Share(double part, double whole) => whole > 0 ? part / whole : 0;
        var cpu = Sum(p => p.Cpu);
        Cpu.Update($"{cpu:0}% of {s.Cpu.Load:0}%", cpu / 100);
        ShowGpu(0, Radeon, RadeonVram);
        ShowGpu(1, GeForce, GeForceVram);
        var ram = Sum(p => p.Ram);
        Ram.Update($"{Fmt.Gib(ram)} of {Fmt.Gib(s.Memory.Total)} GB", Share(ram, s.Memory.Total));
        int Of(params AgentState[] states) => agents.Count(a => states.Contains(a.State));
        Summary = string.Join(", ", new[]
        {
            (Of(AgentState.Working, AgentState.Active), "working"), (Of(AgentState.JobsRunning), "idle with jobs running"),
            (Of(AgentState.Idle), "idle"), (Of(AgentState.Ended), "ended with processes left"),
        }.Where(x => x.Item1 > 0).Select(x => $"{x.Item1} {x.Item2}")) + $"    {agents.Sum(a => a.Processes.Length)} of {s.Processes.Length} processes";
        var vmCpu = s.Processes.Where(p => p.Name.StartsWith("vmmem", StringComparison.OrdinalIgnoreCase)).Sum(p => p.Cpu);
        Excluded = $"Not included: WSL2 and Docker, {vmCpu:0}% CPU and {Fmt.Gib(s.Memory.VmBytes)} GB. Windows cannot split it by agent.";
        ShowExcluded = vmCpu >= 5 || s.Memory.VmBytes >= s.Memory.Total / 8;
        SummaryTip = Summary + "\n" + Excluded;

        var at = 0;
        var value = ProcRow.Value(Sort.Key);
        // Sorting by the smoothed load keeps rows from trading places every second.
        var ordered = Sort.Key switch
        {
            "Name" => Sort.Order(agents, a => a.Title),
            "State" => Sort.Order(agents, a => Describe(a.State).Item1),
            "Time" => Sort.Order(agents, a => a.Running),
            "Count" => Sort.Order(agents, a => a.Processes.Length),
            _ => Sort.Order(agents, a => Sort.Key == "Cpu" ? Math.Round(a.RecentCpu, 1) : value(a.Total))
        };
        foreach (var a in ordered.ThenBy(a => a.State).ThenBy(a => a.Title))
            Show(a);
        if (reading.Unattributed is { } rest) Show(rest);
        while (Lines.Count > at) Lines.RemoveAt(Lines.Count - 1);

        void ShowGpu(int i, Stat load, Stat vram)
        {
            var v = Math.Min(100, Sum(p => p.Gpu[i]));
            var used = Sum(p => p.Vram[i]);
            load.Update($"{v:0}%", v / 100);
            vram.Update($"{Fmt.Gib(used)} of {Fmt.Gib(s.Gpus[i].VramTotal)} GB", Share(used, s.Gpus[i].VramTotal));
        }

        AgentLine Next(string key, ProcReading cells, bool isAgent)
        {
            if (at == Lines.Count) Lines.Add(new());
            var line = Lines[at++];
            (line.Key, line.IsAgent) = (key, isAgent);
            line.Cells.Show(cells);
            return line;
        }

        void Show(AgentGroup a)
        {
            var open = _expanded.Contains(a.Key);
            var line = Next(a.Key, a.Total, true);
            var (state, dot, ink, tip) = Describe(a.State);
            line.Icon = open ? "\uE70D" : "\uE76C";
            (line.State, line.Dot, line.Ink) = (state, dot, ink);
            line.Title = a.Title;
            line.Note = string.Join("  ", new[] { a.Kind == a.Title ? "" : a.Kind, ShortFolder(a.Folder) }.Where(x => x != ""));
            line.Time = a.Running is { } t ? Duration(t) : "";
            line.Count = $"{a.Processes.Length}";
            line.Tip = string.Join("\n", new[] { a.Title, a.Folder, tip }.Where(x => x != ""));
            if (!open) return;
            var children = Sort.Processes(a.Processes).ToArray();
            foreach (var p in children.Take(MaxChildren)) Child(p, p.Name, p.Detail);
            var others = children.Skip(MaxChildren).ToArray();
            if (others.Length == 0) return;
            double Rest(Func<ProcReading, double> of) => others.Sum(of);
            Child(new(0, "", "", Rest(p => p.Cpu), [Math.Min(100, Rest(p => p.Gpu[0])), Math.Min(100, Rest(p => p.Gpu[1]))],
                [Rest(p => p.Vram[0]), Rest(p => p.Vram[1])], Rest(p => p.Ram), Rest(p => p.IoBps)), $"{others.Length} more", "");

            void Child(ProcReading p, string name, string detail)
            {
                var child = Next(a.Key, p, false);
                (child.Icon, child.State, child.Dot, child.Ink) = ("", "", Brushes.Transparent, Palette.Ink);
                (child.Title, child.Note, child.Time, child.Count) = (name, detail, "", "");
                child.Tip = p.Pid == 0 ? "" : $"{name}  {detail}\nPID {p.Pid}";
            }
        }
    }

    private static (string, Brush, Brush, string) Describe(AgentState state) => state switch
    {
        AgentState.Working => ("Working", Palette.Ink, Palette.Ink, "The agent reports that it is working."),
        AgentState.JobsRunning => ("Jobs running", Palette.Ink, Palette.Ink, "The agent is idle, but processes it started are using the CPU."),
        AgentState.Active => ("Active", Palette.Ink, Palette.Ink, "Judged by CPU load. This app does not report a status."),
        AgentState.Ended => ("Ended", Palette.Muted, Palette.Ink, "The agent has exited. These processes are still running."),
        AgentState.Unattributed => ("", Brushes.Transparent, Palette.Muted,
            "Console programs whose parent has exited and that carry no proof of who started them.\nThey may or may not come from an agent, and are not in the totals."),
        _ => ("Idle", Palette.Grid, Palette.Muted, "Nothing it started is using much CPU."),
    };

    /// <summary>The project's folder name, plus the worktree's when there is one. The tooltip has the full path.</summary>
    internal static string ShortFolder(string path)
    {
        const string worktrees = @"\.claude\worktrees\";
        var parts = path.TrimEnd('\\').Split(worktrees);
        var project = parts[0][(parts[0].LastIndexOf('\\') + 1)..];
        return parts.Length > 1 ? $"{project} / {parts[1]}" : project;
    }

    private static string Duration(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours}h" : t.TotalHours >= 1 ? $"{t.Hours}h {t.Minutes}m" : $"{t.Minutes}m";
}
