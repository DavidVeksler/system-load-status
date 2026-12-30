using System.Globalization;
using System.Windows.Media;
using SystemLoad.Sensors;

namespace SystemLoad.Ui;

public sealed record RadioRow(string Band, string Channel, string Clients, double Fraction, string Airtime, Level Level);
public sealed record ClientRow(string Name, string Address, string Link, string Signal, string Down, string Up, string Total);
public sealed record AwayRow(string Name, string Address, string Since, Level Level)
{
    public Brush Brush => Palette.For(Level, Palette.Muted);
}

/// <summary>The Home network pane, and its share of the alert row. Refresh runs every second and only reads the monitor's latest result.</summary>
public sealed class HomeNetworkViewModel : Observable
{
    private const double NoReplyMs = 1000;
    private static readonly CultureInfo C = CultureInfo.InvariantCulture;
    private readonly HomeNetworkMonitor _monitor = new();
    private HomeNetworkReading? _shown;
    private string _problem = "", _apTitle = "", _apDetail = "", _clientsTitle = "Top clients";
    private double _controllerOpacity = 1;
    private RadioRow[] _radios = [];
    private ClientRow[] _clients = [];
    private AwayRow[] _away = [];

    public TableSort ClientSort { get; }
    public TableSort RadioSort { get; }
    public TableSort AwaySort { get; }

    public HomeNetworkViewModel()
    {
        ClientSort = new(Resort);
        RadioSort = new(Resort);
        AwaySort = new(Resort);
        AwaySort.Select("Since");
        _monitor.Start();
    }

    private void Resort()
    {
        if (_shown != null) ShowTables(_shown, DateTime.Now);
    }

    public Stat Internet { get; } = new("Internet", Palette.Neutral);
    public Stat Gateway { get; } = new("Gateway", Palette.Neutral);
    public Stat Controller { get; } = new("UniFi controller", Palette.Neutral);
    public Stat Monitor { get; } = new("Health monitor", Palette.Neutral);
    public Stat[] Network => [Internet, Gateway, Controller, Monitor];
    public Stat ApState { get; } = new("Access point", Palette.Neutral);
    public Stat ApTraffic { get; } = new("To clients", Palette.Neutral);
    public Stat ApCpu { get; } = new("CPU", Palette.Neutral);
    public Stat ApMemory { get; } = new("Memory", Palette.Neutral);
    public Stat[] AccessPoint => [ApState, ApTraffic, ApCpu, ApMemory];
    public Sparkline Latency { get; } = new() { MinimumTop = 20, Format = v => v >= NoReplyMs ? "Internet: no reply" : $"Internet {v:0} ms" };
    public Sparkline Traffic { get; } = new() { MinimumTop = 100_000, Format = v => Fmt.Rate(v) + " total" };

    /// <summary>Why the controller's figures are missing or old. Empty when they are current.</summary>
    public string Problem { get => _problem; private set => Set(ref _problem, value); }
    public string ApTitle { get => _apTitle; private set => Set(ref _apTitle, value); }
    public string ApDetail { get => _apDetail; private set => Set(ref _apDetail, value); }
    public string ClientsTitle { get => _clientsTitle; private set => Set(ref _clientsTitle, value); }
    /// <summary>Old figures are dimmed.</summary>
    public double ControllerOpacity { get => _controllerOpacity; private set => Set(ref _controllerOpacity, value); }
    public RadioRow[] Radios { get => _radios; private set => Set(ref _radios, value); }
    public ClientRow[] Clients { get => _clients; private set => Set(ref _clients, value); }
    public AwayRow[] Away { get => _away; private set => Set(ref _away, value); }
    public IReadOnlyList<Alert> Alerts { get; private set; } = [];

    public void Refresh() => Show(_monitor.Latest, DateTime.Now);

    internal void Show(HomeNetworkReading r, DateTime now)
    {
        ShowPing(Internet, r.Internet, HomeNetworkProfile.InternetMs);
        ShowPing(Gateway, r.Gateway, HomeNetworkProfile.GatewayMs);
        if (r.Internet.Count > 0) Latency.Push(r.Internet.LastMs ?? NoReplyMs);

        var c = r.Controller;
        var stale = c is not null && now - c.At > HomeNetworkProfile.StaleAfter;
        Problem = c is null ? r.ControllerError ?? "" : stale ? $"{r.ControllerError ?? "No new controller data"}. Figures are from {When(c.At, now)}" : "";
        ControllerOpacity = stale ? 0.45 : 1;
        Controller.Update(c is null ? r.ControllerError is null ? "Connecting" : "No data" : stale ? "No answer" : "Online",
            note: c is null ? "" : $"v{c.Version}, {Ago(now - c.At)} ago", level: stale || c is null && r.ControllerError is not null ? Level.Warning : Level.Normal);
        var monitorOld = r.MonitorRanAt is not { } ran || now - ran > HomeNetworkProfile.MonitorStaleAfter;
        Monitor.Update(monitorOld ? "Not running" : "Running", note: r.MonitorRanAt is { } at ? $"ran {Ago(now - at)} ago" : "no results found",
            level: monitorOld && (c is not null || r.ControllerError is not null) ? Level.Warning : Level.Normal);

        ShowAccessPoint(r, stale, now);
        Alerts = FindAlerts(r, stale, now);
        if (ReferenceEquals(_shown?.Controller, c) && ReferenceEquals(_shown?.InfrastructureDown, r.InfrastructureDown)) return;
        _shown = r;

        ShowTables(r, now);
    }

    private void ShowTables(HomeNetworkReading r, DateTime now)
    {
        var c = r.Controller;
        ClientsTitle = c is null ? "Clients" : $"Clients ({c.Clients.Length})";
        var clients = c?.Clients ?? [];
        var ordered = ClientSort.Key switch
        {
            "Name" => ClientSort.Order(clients, x => x.Name),
            "Link" => ClientSort.Order(clients, x => x.Link),
            "Signal" => ClientSort.Order(clients, x => x.SignalDbm),
            "Down" => ClientSort.Order(clients, x => x.DownBps),
            "Up" => ClientSort.Order(clients, x => x.UpBps),
            "Total" => ClientSort.Order(clients, x => x.SessionBytes),
            _ => clients.OrderByDescending(x => x.DownBps + x.UpBps)
        };
        Clients = [.. ordered.ThenByDescending(x => x.SessionBytes)
            .Select(x => new ClientRow(x.Name, x.Address, x.Link, x.SignalDbm is { } s ? $"{s} dBm" : "", Rate(x.DownBps), Rate(x.UpBps), Size(x.SessionBytes)))];
        var radios = c?.AccessPoint?.Radios ?? [];
        IEnumerable<RadioReading> byRadio = RadioSort.Key switch
        {
            "Band" => RadioSort.Order(radios, x => x.Band),
            "Channel" => RadioSort.Order(radios, x => x.Channel),
            "Clients" => RadioSort.Order(radios, x => x.Clients),
            "Airtime" => RadioSort.Order(radios, x => x.AirtimePct),
            _ => radios
        };
        Radios = [.. byRadio.Select(x => new RadioRow(x.Band, $"ch {x.Channel}, {x.WidthMhz} MHz",
            x.Clients == 1 ? "1 client" : $"{x.Clients} clients", x.AirtimePct / 100, $"{x.AirtimePct:0}%", HomeNetworkProfile.AirtimePct.Of(x.AirtimePct)))];
        // Infrastructure that went down this week is news. Older entries are usually retired devices.
        var away = r.InfrastructureDown.Concat(c?.Away ?? []);
        var byDevice = AwaySort.Key == "Name" ? AwaySort.Order(away, x => x.Name) : AwaySort.Order(away, x => x.Since);
        Away = [.. byDevice.Select(d => new AwayRow(d.Name, d.Address,
            When(d.Since, now), d.Infrastructure && now - d.Since < TimeSpan.FromDays(7) ? Level.Warning : Level.Normal))];
    }

    private static void ShowPing(Stat stat, PingReading p, Limits latency)
    {
        if (p.Count == 0) { stat.Update("Checking"); return; }
        var level = p.DownSince is not null ? Level.Critical : (Level)Math.Max((int)LossLevel(p), (int)latency.Of(p.AverageMs));
        stat.Update(p.DownSince is not null ? "Down" : p.LastMs is { } ms ? ms < 1 ? "<1 ms" : $"{ms:0} ms" : "No reply",
            note: p.AverageMs is { } avg ? $"avg {avg:0.0} ms, {p.LossPct:0}% lost" : $"{p.LossPct:0}% lost", level: level);
    }

    /// <summary>One lost ping in a short history is not a trend.</summary>
    private static Level LossLevel(PingReading p) => p.Count < 12 ? Level.Normal : HomeNetworkProfile.LossPct.Of(p.LossPct);

    private void ShowAccessPoint(HomeNetworkReading r, bool stale, DateTime now)
    {
        var ap = r.Controller?.AccessPoint;
        var (state, level) = Status(r, stale, now);
        ApState.Update(state, note: ap is null || stale ? "" : "up " + Ago(ap.Uptime), level: level);
        if (ap is null)
        {
            ApDetail = r.Controller is null ? "" : "No access point adopted";
            return;
        }
        ApTitle = ap.Name;
        ApDetail = $"{ap.Model}, firmware {ap.Firmware}{(ap.UpdateAvailable ? " (update available)" : "")}, {ap.UplinkMbps} Mbps uplink"
            + (ap.TempC is { } t ? $", {t:0}°" : "");
        ApTraffic.Update(stale ? "n/a" : Fmt.Rate(ap.DownBps), note: stale ? "" : "from " + Fmt.Rate(ap.UpBps));
        ApCpu.Update(Fmt.Num(stale ? null : ap.CpuPct, "%"));
        ApMemory.Update(Fmt.Num(stale ? null : ap.MemoryPct, "%"));
        if (!stale) Traffic.Push(ap.DownBps + ap.UpBps);
    }

    /// <summary>A ping proves the wired link; the controller proves the access point still reports.</summary>
    private static (string, Level) Status(HomeNetworkReading r, bool stale, DateTime now)
    {
        if (r.AccessPoint.DownSince is not null) return ("Offline", Level.Critical);
        if (r.Controller?.AccessPoint is not { } ap || stale) return r.AccessPoint.LastMs is null ? ("Unknown", Level.Normal) : ("Answers ping", Level.Normal);
        if (!ap.Online) return (ap.State, ap.State is "Updating" or "Provisioning" ? Level.Normal : Level.Warning);
        return r.Controller.At - ap.LastSeen > HomeNetworkProfile.SilentAfter ? ("Not reporting", Level.Warning) : ("Online", Level.Normal);
    }

    private static List<Alert> FindAlerts(HomeNetworkReading r, bool stale, DateTime now)
    {
        var alerts = new List<Alert>();
        var (state, level) = Status(r, stale, now);
        if (r.Internet.DownSince is { } internet)
            alerts.Add(new(r.Gateway.DownSince is null ? $"Internet down since {When(internet, now)}, gateway answers"
                : $"Internet and gateway down since {When(internet, now)}", Level.Critical));
        else if (LossLevel(r.Internet) == Level.Critical) alerts.Add(new($"Internet is losing {r.Internet.LossPct:0}% of pings", Level.Warning));
        if (r.AccessPoint.DownSince is { } ap) alerts.Add(new($"Access point offline since {When(ap, now)}", Level.Critical));
        else if (level != Level.Normal) alerts.Add(new($"Access point: {state.ToLowerInvariant()}", level));
        if (!stale && r.Controller?.AccessPoint is { Online: true, UplinkMbps: > 0 and < HomeNetworkProfile.MinUplinkMbps } slow)
            alerts.Add(new($"Access point cable dropped to {slow.UplinkMbps} Mbps", Level.Warning));
        return alerts;
    }

    private static string Ago(TimeSpan t) => t.TotalSeconds < 60 ? $"{Math.Max(0, t.TotalSeconds):0} s" : t.TotalHours < 1 ? $"{(int)t.TotalMinutes} min"
        : t.TotalDays < 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" : $"{(int)t.TotalDays}d {t.Hours}h";
    private static string When(DateTime t, DateTime now) => t.Date == now.Date ? t.ToString("HH:mm", C)
        : now - t < TimeSpan.FromDays(7) ? t.ToString("ddd HH:mm", C) : t.ToString("d MMM", C);
    private static string Rate(double bps) => bps < 1000 ? "" : Fmt.Rate(bps);
    private static string Size(double bytes) => bytes >= 1e9 ? (bytes / 1e9).ToString("0.0", C) + " GB" : (bytes / 1e6).ToString("0", C) + " MB";
}
