using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Input;
using SystemLoad.Sensors;

namespace SystemLoad.Ui;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
    }
}

/// <summary>A labelled number with an optional second line and an optional bar.</summary>
public sealed class Stat(string label, Brush accent) : Observable
{
    private string _value = "", _note = "";
    private double _fraction;
    public string Label { get; } = label;
    public Brush Accent { get; } = accent;
    public string Value { get => _value; private set => Set(ref _value, value); }
    private Brush _noteInk = Palette.Muted;
    public Brush NoteInk { get => _noteInk; private set => Set(ref _noteInk, value); }
    public string Note { get => _note; private set => Set(ref _note, value); }
    public double Fraction { get => _fraction; private set => Set(ref _fraction, value); }
    private Brush _ink = Palette.Ink;
    public Brush Ink { get => _ink; set => Set(ref _ink, value); }
    private Level _level;
    public Level Level { get => _level; private set => Set(ref _level, value); }

    public void Update(string value, double fraction = 0, string note = "", Level level = Level.Normal, Level noteLevel = Level.Normal)
    {
        Value = value;
        Fraction = fraction;
        Note = note;
        Level = level;
        Ink = Palette.For(level, Palette.Ink);
        NoteInk = Palette.For(noteLevel, Palette.Muted);
    }
}

/// <summary>Shared shape of the CPU card and both GPU cards.</summary>
public sealed class ChipCard(string name, string role, Brush accent) : Observable
{
    private string _load = "0", _busiest = "";
    public string Name { get; } = name;
    public string Role { get; } = role;
    public Brush Accent { get; } = accent;
    private Brush _loadBrush = Palette.Ink;
    public Brush LoadBrush { get => _loadBrush; set => Set(ref _loadBrush, value); }
    public string Load { get => _load; set => Set(ref _load, value); }
    public string Busiest { get => _busiest; set => Set(ref _busiest, value); }
    public Sparkline History { get; } = new() { Accent = accent, Top = 100 };
    public Stat Temperature { get; } = new("Temperature", accent);
    public Stat Power { get; } = new("Power", accent);
    public Stat Clock { get; } = new("Clock", accent);
    public Stat Fourth { get; init; } = new("Fan", accent);
    public Stat[] Tiles => [Temperature, Power, Clock, Fourth];
    public Stat Vram { get; } = new("VRAM", accent);
    public Stat[] Engines { get; init; } = [];
    public Tool[] Tools { get; init; } = [];
}

public sealed class DriveRow(string letter) : Observable
{
    private string _label = "", _free = "", _activity = "", _tip = "";
    private double _fraction;
    public string Letter { get; } = letter;
    public string Label { get => _label; set => Set(ref _label, value); }
    public string Free { get => _free; set => Set(ref _free, value); }
    public string Activity { get => _activity; set => Set(ref _activity, value); }
    public string Tip { get => _tip; set => Set(ref _tip, value); }
    public double Fraction { get => _fraction; set => Set(ref _fraction, value); }
    private Brush _ink = Palette.Ink;
    public Brush Ink { get => _ink; set => Set(ref _ink, value); }
    private Level _level;
    public Level Level { get => _level; set => Set(ref _level, value); }
}

public sealed class NetRow(string name) : Observable
{
    private string _down = "", _up = "", _link = "";
    public string Name { get; } = name;
    public string Down { get => _down; set => Set(ref _down, value); }
    public string Up { get => _up; set => Set(ref _up, value); }
    public string Link { get => _link; set => Set(ref _link, value); }
    public Sparkline History { get; } = new() { MinimumTop = 100_000, Format = v => Fmt.Rate(v) + " total" };
}

public sealed class ProcRow : Observable
{
    private string _name = "", _detail = "", _cpu = "", _radeon = "", _geForce = "", _radeonVram = "", _geForceVram = "", _ram = "", _io = "";
    public int Pid { get; set; }
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Detail { get => _detail; set => Set(ref _detail, value); }
    public string Cpu { get => _cpu; set => Set(ref _cpu, value); }
    public string Radeon { get => _radeon; set => Set(ref _radeon, value); }
    public string RadeonVram { get => _radeonVram; set => Set(ref _radeonVram, value); }
    public string GeForce { get => _geForce; set => Set(ref _geForce, value); }
    public string GeForceVram { get => _geForceVram; set => Set(ref _geForceVram, value); }
    public string Ram { get => _ram; set => Set(ref _ram, value); }
    public string Io { get => _io; set => Set(ref _io, value); }

    public void Show(ProcReading p)
    {
        Pid = p.Pid;
        Name = p.Name;
        Detail = p.Detail;
        Cpu = Fmt.Pct(p.Cpu);
        Radeon = Fmt.Pct(p.Gpu[0]);
        RadeonVram = p.Vram[0] < 1 << 20 ? "" : Fmt.Mem(p.Vram[0]);
        GeForce = Fmt.Pct(p.Gpu[1]);
        GeForceVram = p.Vram[1] < 1 << 20 ? "" : Fmt.Mem(p.Vram[1]);
        Ram = Fmt.Mem(p.Ram);
        Io = p.IoBps < 1000 ? "" : Fmt.Rate(p.IoBps);
    }

    /// <summary>The number behind a column, for sorting.</summary>
    public static Func<ProcReading, double> Value(string column) => column switch
    {
        "Radeon" => p => p.Gpu[0], "RadeonVram" => p => p.Vram[0], "GeForce" => p => p.Gpu[1],
        "GeForceVram" => p => p.Vram[1], "Ram" => p => p.Ram, "Io" => p => p.IoBps, _ => p => p.Cpu,
    };
}

public sealed record Alert(string Text, Level Level)
{
    public string Icon => Level == Level.Critical ? "\uEA39" : "\uE7BA"; // Segoe Fluent: error badge, warning triangle
    public Brush Brush => Palette.For(Level, Palette.Muted);
}

public sealed class TableSort(Action changed)
{
    private readonly Dictionary<string, SortColumn> _columns = [];
    public string Key { get; private set; } = "";
    public bool Descending { get; private set; }
    public SortColumn this[string key] => _columns.TryGetValue(key, out var column) ? column : Column(key, key);

    public SortColumn Column(string key, string title, Brush? dot = null, string? tip = null) =>
        _columns[key] = new SortColumn(Select, key, title, dot, tip);

    public void Select(string key)
    {
        if (Key != "") this[Key].Arrow = "";
        Descending = Key == key ? !Descending : key is not ("Name" or "Address" or "State" or "Repository" or "Branch"
            or "Commit" or "Status" or "Link" or "Band" or "Channel" or "LastActive" or "Unmerged");
        Key = key;
        this[key].Arrow = Descending ? "\uE70D" : "\uE70E";
        changed();
    }

    public IOrderedEnumerable<T> Order<T, TValue>(IEnumerable<T> rows, Func<T, TValue> value) =>
        Descending ? rows.OrderByDescending(value) : rows.OrderBy(value);

    public IOrderedEnumerable<ProcReading> Processes(IEnumerable<ProcReading> rows) =>
        (Key == "Name" ? Order(rows, p => p.Name) : Order(rows, ProcRow.Value(Key)))
        .ThenByDescending(p => p.Cpu).ThenByDescending(p => p.Ram);
}

public sealed class SortColumn(Action<string> select, string key, string title, Brush? dot, string? tip) : Observable, ICommand
{
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => select(Key);
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    private string _arrow = "";
    public string Key { get; } = key;
    public string Title { get; } = title;
    public Brush Dot { get; } = dot ?? Brushes.Transparent;
    public string? Tip { get; } = tip;
    public bool HasDot { get; } = dot is not null;
    public string Arrow { get => _arrow; set => Set(ref _arrow, value); }
}

public sealed class MainViewModel : Observable
{
    private const int MaxRows = 40;
    private const string EngineTip = "Time on the process's busiest engine, as Task Manager counts it.\nThis can exceed the card's load above, which the driver measures.";
    private Snapshot? _last;
    internal ProcReading[] CurrentProcesses => _last?.Processes ?? [];
    private string _status = "Starting sensors";
    private bool _grouped;

    /// <summary>Last launch failure. Shown with the alerts until the next launch.</summary>
    public string Notice { get; set; } = "";

    public ChipCard Cpu { get; } = new(MachineProfile.CpuName, MachineProfile.CpuRole, Palette.Cpu) { Fourth = new("Busy threads", Palette.Cpu), Tools = Tools.Cpu };
    public ChipCard Radeon { get; } = Gpu(MachineProfile.Radeon, Palette.Radeon, Tools.Radeon);
    public ChipCard GeForce { get; } = Gpu(MachineProfile.GeForce, Palette.GeForce, Tools.GeForce);
    public ThreadBars Threads { get; } = new();
    public Stat Ram { get; } = new("Physical", Palette.Neutral);
    public Stat Commit { get; } = new("Committed", Palette.Neutral);
    public Stat TotalPower { get; } = new("Total power", Palette.Neutral);
    public Stat Vm { get; } = new("WSL2 and Docker", Palette.Neutral);
    public ObservableCollection<Stat> Temperatures { get; } = [];
    public Stat[] Memory => [Ram, Commit, Vm];
    public ObservableCollection<DriveRow> Drives { get; } = [];
    public ObservableCollection<NetRow> Networks { get; } = [];
    public ObservableCollection<ProcRow> Processes { get; } = [];
    public ObservableCollection<Alert> Alerts { get; } = [];
    public HomeNetworkViewModel HomeNetwork { get; } = new();
    public string Status { get => _status; set => Set(ref _status, value); }
    public AgentsModel Agents { get; } = new();
    public SortColumn[] Columns { get; }

    public static SortColumn[] NewColumns(TableSort sort) =>
    [
        sort.Column("Cpu", "CPU", Palette.Cpu), sort.Column("Radeon", "R9700", Palette.Radeon, EngineTip), sort.Column("RadeonVram", "VRAM", Palette.Radeon),
        sort.Column("GeForce", "RTX 3060", Palette.GeForce, EngineTip), sort.Column("GeForceVram", "VRAM", Palette.GeForce), sort.Column("Ram", "RAM"), sort.Column("Io", "I/O"),
    ];

    public bool Grouped { get => _grouped; set { Set(ref _grouped, value); UpdateProcesses(); } }

    public TableSort Sort { get; }
    public MainViewModel()
    {
        Sort = new(UpdateProcesses);
        Columns = NewColumns(Sort);
        Sort.Select("Cpu");
    }

    private static ChipCard Gpu(GpuProfile p, Brush accent, Tool[] tools) =>
        new(p.Name, "", accent) { Engines = [.. p.Engines.Select(e => new Stat(e.Label, accent))], Tools = tools };

    public void Update(Snapshot s)
    {
        _last = s;
        UpdateCpu(s.Cpu);
        Cpu.Busiest = s.Processes.GroupBy(p => p.Name).MaxBy(g => g.Sum(p => p.Cpu))?.Key ?? "";
        UpdateGpu(Radeon, s.Gpus[0]);
        UpdateGpu(GeForce, s.Gpus[1]);

        UpdateTotalPower(s);
        UpdateTemperatures(s);
        var m = s.Memory;
        double ram = m.Used / m.Total, commit = m.Commit / m.CommitLimit;
        Ram.Update($"{Fmt.Gib(m.Used)} of {Fmt.Gib(m.Total)} GB", ram, level: MachineProfile.Ram.Of(ram));
        Commit.Update($"{Fmt.Gib(m.Commit)} of {Fmt.Gib(m.CommitLimit)} GB", commit, level: MachineProfile.Commit.Of(commit));
        Vm.Update($"{Fmt.Gib(m.VmBytes)} GB", m.VmBytes / m.Total);

        Sync(Drives, s.Drives, d => d.Letter, (r, d) => r.Letter == d.Letter, d => new(d.Letter), (r, d) =>
        {
            r.Label = d.Label;
            r.Free = Fmt.Gb(d.Free) + " free";
            r.Fraction = 1 - d.Free / d.Total;
            r.Level = MachineProfile.DiskFreeFraction.Of(d.Free / d.Total);
            r.Ink = Palette.For(r.Level, Palette.Ink);
            r.Activity = d.ReadBps + d.WriteBps < 1000 ? "idle" : Fmt.Rate(d.ReadBps + d.WriteBps);
            r.Tip = $"{Fmt.Gb(d.Total - d.Free)} used of {Fmt.Gb(d.Total)}\nRead {Fmt.Rate(d.ReadBps)}, write {Fmt.Rate(d.WriteBps)}, busy {d.Active:0}%";
        });
        Sync(Networks, s.Networks, n => n.Name, (r, n) => r.Name == n.Name, n => new(n.Name), (r, n) =>
        {
            r.Down = Fmt.Rate(n.DownBps);
            r.Up = Fmt.Rate(n.UpBps);
            r.Link = $"{n.LinkBps / 1e6:0} Mbps link";
            r.History.Push(n.DownBps + n.UpBps);
        });
        HomeNetwork.Refresh();
        UpdateAlerts(s, commit, ram);
        UpdateProcesses();
        Agents.Update(s);
        Status = $"{s.Processes.Length} processes    Up {(int)s.Uptime.TotalDays}d {s.Uptime.Hours}h {s.Uptime.Minutes}m";
    }

    /// <summary>Sums the chips that report power, and names any that do not so a partial total is not mistaken for a full one.</summary>
    private void UpdateTotalPower(Snapshot s)
    {
        (string Name, double? Watts)[] parts = [("CPU", s.Cpu.Watts), .. s.Gpus.Select(g => (g.Profile.Name, g.Watts))];
        var missing = parts.Where(p => p.Watts is null).Select(p => p.Name).ToArray();
        var total = Fmt.Num(missing.Length == parts.Length ? null : parts.Sum(p => p.Watts ?? 0), " W");
        TotalPower.Update(missing.Length is 0 || missing.Length == parts.Length ? total : $"{total} without {string.Join(", ", missing)}",
            note: string.Join("\n", parts.Select(p => $"{p.Name}: {Fmt.Num(p.Watts, " W")}"))
                + "\nExcludes the motherboard, RAM, drives, fans and power supply losses.");
    }

    private void UpdateTemperatures(Snapshot s)
    {
        GpuReading r = s.Gpus[0], g = s.Gpus[1];
        var at = 0;
        Show("CPU", Palette.Cpu, s.Cpu.TempC, MachineProfile.CpuTemp);
        Show("Liquid", Palette.Cpu, s.Liquid?.TempC, MachineProfile.Liquid, s.Liquid is { } l ? $"pump {l.PumpRpm} rpm" : "");
        Show("R9700", Palette.Radeon, r.TempC, r.Profile.Core);
        Show("R9700 hot spot", Palette.Radeon, r.HotSpotC, r.Profile.HotSpot);
        Show("R9700 memory", Palette.Radeon, r.MemoryTempC, r.Profile.Memory);
        Show("RTX 3060", Palette.GeForce, g.TempC, g.Profile.Core);
        foreach (var d in s.DriveTemps) Show("Drive " + d.Letter, Palette.Neutral, d.TempC, d.Limits);
        while (Temperatures.Count > at) Temperatures.RemoveAt(at);

        void Show(string label, Brush accent, double? value, Limits limits, string note = "")
        {
            if (at == Temperatures.Count) Temperatures.Add(new(label, accent));
            else if (Temperatures[at].Label != label) Temperatures[at] = new(label, accent);
            Temperatures[at++].Update(Fmt.Num(value, "°"), note: note == "" ? $"warns at {limits.Warn:0}°" : note, level: limits.Of(value));
        }
    }

    private void UpdateCpu(CpuReading c)
    {
        Cpu.Load = $"{c.Load:0}";
        Cpu.LoadBrush = Palette.For(MachineProfile.Utilization.Of(c.Load), Palette.Ink);
        Cpu.History.Push(c.Load);
        Threads.Update(c.Threads);
        Cpu.Temperature.Update(Fmt.Num(c.TempC, "°"), note: c.TempC is null ? "needs Afterburner" : "", level: MachineProfile.CpuTemp.Of(c.TempC));
        Cpu.Power.Update(Fmt.Num(c.Watts, " W"));
        Cpu.Clock.Update($"{c.Mhz / 1000:0.00} GHz");
        Cpu.Fourth.Update($"{c.Threads.Count(t => t > 90)} of {c.Threads.Length}");
    }

    private static void UpdateGpu(ChipCard card, GpuReading g)
    {
        card.Load = $"{g.Load:0}";
        card.LoadBrush = Palette.For(MachineProfile.Utilization.Of(g.Load), Palette.Ink);
        card.History.Push(g.Load);
        for (var i = 0; i < card.Engines.Length; i++)
        {
            if (g.Engines.TryGetValue(g.Profile.Engines[i].Key, out var v))
                card.Engines[i].Update($"{v:0}%", v / 100, level: MachineProfile.Utilization.Of(v));
            else card.Engines[i].Update("—");
        }
        card.Busiest = g.Load < 1 ? "idle" : card.Engines.FirstOrDefault(e => e.Fraction == g.Load / 100)?.Label ?? "";
        var vram = g.VramTotal > 0 ? g.VramUsed / g.VramTotal : 0;
        card.Vram.Update($"{Fmt.Gib(g.VramUsed)} of {Fmt.Gib(g.VramTotal)} GB", vram, g.MemoryTempC is { } mt ? $"{mt:0}°" : "", level: MachineProfile.Vram.Of(vram), noteLevel: g.Profile.Memory.Of(g.MemoryTempC));
        card.Temperature.Update(Fmt.Num(g.TempC, "°"),
            note: g.HotSpotC is { } hot ? $"hot spot {hot:0}°" : "", level: g.Profile.Core.Of(g.TempC), noteLevel: g.Profile.HotSpot.Of(g.HotSpotC));
        card.Power.Update(Fmt.Num(g.Watts, " W"), note: g.LimitWatts is { } lim ? $"limit {lim:0} W" : "");
        card.Clock.Update(Fmt.Num(g.Mhz, " MHz"));
        card.Fourth.Update(Fmt.Num(g.FanRpm, " rpm"), note: g.FanPercent is { } f ? $"{f:0}%" : "");
    }

    private void UpdateAlerts(Snapshot s, double commit, double ram)
    {
        var alerts = new List<Alert>();
        void Add(Level level, string text) { if (level != Level.Normal) alerts.Add(new(text, level)); }
        Add(MachineProfile.CpuTemp.Of(s.Cpu.TempC), $"CPU {s.Cpu.TempC:0}°");
        Add(MachineProfile.Liquid.Of(s.Liquid?.TempC), $"Liquid {s.Liquid?.TempC:0}°");
        foreach (var t in s.DriveTemps) Add(t.Limits.Of(t.TempC), $"Drive {t.Letter} {t.TempC:0}°");
        foreach (var g in s.Gpus)
        {
            Add(g.Profile.Core.Of(g.TempC), $"{g.Profile.Name} {g.TempC:0}°");
            Add(g.Profile.HotSpot.Of(g.HotSpotC), $"{g.Profile.Name} hot spot {g.HotSpotC:0}°");
            Add(g.Profile.Memory.Of(g.MemoryTempC), $"{g.Profile.Name} memory {g.MemoryTempC:0}°");
            if (g.VramTotal > 0) Add(MachineProfile.Vram.Of(g.VramUsed / g.VramTotal), $"{g.Profile.Name} VRAM {g.VramUsed / g.VramTotal:P0}");
        }
        Add(MachineProfile.Ram.Of(ram), $"RAM {ram:P0} used");
        Add(MachineProfile.Commit.Of(commit), $"Commit charge {commit:P0} of limit");
        foreach (var d in s.Drives) Add(MachineProfile.DiskFreeFraction.Of(d.Free / d.Total), $"{d.Letter} {Fmt.Gb(d.Free)} free");
        alerts.AddRange(HomeNetwork.Alerts);
        if (Notice != "") alerts.Add(new(Notice, Level.Warning));
        foreach (var p in s.Problems) alerts.Add(new(p, Level.Warning));
        alerts = [.. alerts.OrderByDescending(a => a.Level)];
        if (alerts.SequenceEqual(Alerts)) return;
        Alerts.Clear();
        foreach (var a in alerts) Alerts.Add(a);
    }

    private bool _showProcesses = true;

    internal void ShowProcesses(bool visible)
    {
        _showProcesses = visible;
        if (visible) UpdateProcesses();
    }

    private void UpdateProcesses()
    {
        if (!_showProcesses || _last is null) return;
        IEnumerable<ProcReading> all = _last.Processes;
        if (_grouped)
            all = all.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(g => new ProcReading(g.MaxBy(p => p.Cpu)!.Pid, g.Key,
                g.Count() > 1 ? $"{g.Count()} processes" : g.First().Detail, g.Sum(p => p.Cpu),
                [Math.Min(100, g.Sum(p => p.Gpu[0])), Math.Min(100, g.Sum(p => p.Gpu[1]))],
                [g.Sum(p => p.Vram[0]), g.Sum(p => p.Vram[1])], g.Sum(p => p.Ram), g.Sum(p => p.IoBps)));
        var top = Sort.Processes(all).Take(MaxRows).ToList();
        while (Processes.Count < top.Count) Processes.Add(new());
        while (Processes.Count > top.Count) Processes.RemoveAt(Processes.Count - 1);
        for (var i = 0; i < top.Count; i++) Processes[i].Show(top[i]);
    }

    private static void Sync<TRow, TData>(ObservableCollection<TRow> rows, TData[] data, Func<TData, string> key,
        Func<TRow, TData, bool> same, Func<TData, TRow> create, Action<TRow, TData> update)
    {
        for (var i = rows.Count - 1; i >= 0; i--)
            if (!data.Any(d => same(rows[i], d))) rows.RemoveAt(i);
        foreach (var d in data.OrderBy(key))
        {
            var row = rows.FirstOrDefault(r => same(r, d));
            if (row is null) rows.Add(row = create(d));
            update(row, d);
        }
    }
}
