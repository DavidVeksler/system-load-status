using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SystemLoad.Sensors;

/// <summary>Everything specific to David's home network. Change addresses and thresholds here.</summary>
public static class HomeNetworkProfile
{
    /// <summary>Docker publishes the controller on loopback only. Its self-signed certificate is accepted here and nowhere else.</summary>
    public static readonly Uri Controller = new("https://127.0.0.1:18443");
    public const string Site = "default";
    public static readonly string CredentialsFile = Home(@"Projects\.unifi.env");
    /// <summary>Written every 5 minutes by the HomeNetworkHealthMonitor task of the unifi-network repo.</summary>
    public static readonly string HealthMonitorState =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"HomeNetworkMonitor\state.json");

    public const string Gateway = "192.168.0.1", AccessPoint = "192.168.0.48";
    /// <summary>The internet counts as down only when none of these answer.</summary>
    public static readonly string[] InternetHosts = ["1.1.1.1", "8.8.8.8"];

    public static readonly TimeSpan PingEvery = TimeSpan.FromSeconds(10), ControllerEvery = TimeSpan.FromSeconds(15);
    /// <summary>The controller limits sign-in attempts, so wait after a refusal.</summary>
    public static readonly TimeSpan AfterRefusedSignIn = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(60), MonitorStaleAfter = TimeSpan.FromMinutes(15);
    /// <summary>The access point reports about every 10 s.</summary>
    public static readonly TimeSpan SilentAfter = TimeSpan.FromMinutes(3);
    /// <summary>Clients that left longer ago are not listed.</summary>
    public const int AwayWithinHours = 7 * 24;

    public static readonly Limits LossPct = new(5, 20), GatewayMs = new(50, 200), InternetMs = new(150, 500), AirtimePct = new(70, 90);
    /// <summary>The access point's cable has failed before. A drop below gigabit is the first sign.</summary>
    public const int MinUplinkMbps = 1000;

    private static string Home(string path) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path);
}

/// <summary>Ping results for one target over the last ten minutes. LastMs is null when the latest ping was lost.</summary>
public sealed record PingReading(double? LastMs, double? AverageMs, double LossPct, int Count, DateTime? DownSince)
{
    public static readonly PingReading None = new(null, null, 0, 0, null);
}

public sealed record RadioReading(string Band, int Channel, int WidthMhz, int Clients, double AirtimePct);
public sealed record AccessPointReading(string Name, string Model, string Firmware, bool UpdateAvailable, string Address, string State, bool Online,
    DateTime LastSeen, TimeSpan Uptime, double? CpuPct, double? MemoryPct, double? TempC, double DownBps, double UpBps, int UplinkMbps, RadioReading[] Radios);
public sealed record ClientReading(string Name, string Address, string Link, int? SignalDbm, double DownBps, double UpBps, double SessionBytes);
/// <summary>A known device that is not connected. Infrastructure entries come from the health monitor, the rest from the controller.</summary>
public sealed record AwayDevice(string Name, string Address, DateTime Since, bool Infrastructure);
public sealed record ControllerReading(DateTime At, string Version, AccessPointReading? AccessPoint, ClientReading[] Clients, AwayDevice[] Away);

/// <summary>Controller is the last good answer, which may be old; ControllerError says why there is no newer one.</summary>
public sealed record HomeNetworkReading(PingReading Internet, PingReading Gateway, PingReading AccessPoint,
    ControllerReading? Controller, string? ControllerError, AwayDevice[] InfrastructureDown, DateTime? MonitorRanAt);

/// <summary>
/// Polls the home network on two background loops, so a slow controller delays neither the pings nor the
/// one-second readings. Latest never blocks. Only reads: the one POST is the controller's sign-in.
/// </summary>
public sealed class HomeNetworkMonitor
{
    private sealed record PingState(PingReading Internet, PingReading Gateway, PingReading AccessPoint);
    private sealed record ControllerState(ControllerReading? Reading, string? Error, AwayDevice[] InfrastructureDown, DateTime? MonitorRanAt);

    private readonly PingHistory _internet = new(), _gateway = new(), _accessPoint = new();
    private readonly UniFiController _controller = new();
    private volatile PingState _pings = new(PingReading.None, PingReading.None, PingReading.None);
    private volatile ControllerState _state = new(null, null, [], null);

    public HomeNetworkReading Latest
    {
        get
        {
            var (p, c) = (_pings, _state);
            return new(p.Internet, p.Gateway, p.AccessPoint, c.Reading, c.Error, c.InfrastructureDown, c.MonitorRanAt);
        }
    }

    public void Start()
    {
        _ = Task.Run(async () =>
        {
            while (true)
            {
                await PingAll();
                await Task.Delay(HomeNetworkProfile.PingEvery);
            }
        });
        _ = Task.Run(async () =>
        {
            while (true) await Task.Delay(await ReadController());
        });
    }

    /// <summary>One reading for --dump.</summary>
    public static async Task<HomeNetworkReading> ReadOnce()
    {
        var monitor = new HomeNetworkMonitor();
        await Task.WhenAll(monitor.PingAll(), monitor.ReadController());
        return monitor.Latest;
    }

    private async Task PingAll()
    {
        var internet = Task.WhenAll(HomeNetworkProfile.InternetHosts.Select(PingOnce));
        var gateway = PingOnce(HomeNetworkProfile.Gateway);
        var accessPoint = PingOnce(_state.Reading?.AccessPoint?.Address is { Length: > 0 } known ? known : HomeNetworkProfile.AccessPoint);
        _pings = new(_internet.Add((await internet).FirstOrDefault(ms => ms is not null)), _gateway.Add(await gateway), _accessPoint.Add(await accessPoint));
    }

    private static async Task<double?> PingOnce(string host)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(host, 2000);
            return reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
        }
        catch (PingException) { return null; } // no route, for example with the cable out
    }

    /// <summary>Reads the controller and the health monitor's state file. Returns how long to wait before the next try.</summary>
    private async Task<TimeSpan> ReadController()
    {
        var (down, ranAt) = ReadHealthMonitor();
        var wait = HomeNetworkProfile.ControllerEvery;
        ControllerReading? reading = null;
        string? error = null;
        try { reading = await _controller.Read(); }
        catch (SignInRefusedException) { (error, wait) = ("UniFi controller refused the sign-in", HomeNetworkProfile.AfterRefusedSignIn); }
        catch (OperationCanceledException) { error = "UniFi controller timed out"; }
        catch (HttpRequestException e) { error = e.StatusCode is { } s ? $"UniFi controller answered {(int)s}" : "UniFi controller is not answering"; }
        catch (JsonException) { error = "UniFi controller sent an unexpected answer"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or KeyNotFoundException) { error = "UniFi credentials could not be read"; }
        catch (Exception e) { error = $"UniFi reading failed ({e.GetType().Name})"; } // the loop must survive anything
        _state = new(reading ?? _state.Reading, error, down, ranAt);
        return wait;
    }

    private sealed record MonitoredDevice(string Status, DateTime Since, string Address, DateTime LastRun);

    private static (AwayDevice[], DateTime?) ReadHealthMonitor()
    {
        try
        {
            using var file = new FileStream(HomeNetworkProfile.HealthMonitorState, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var devices = JsonSerializer.Deserialize<Dictionary<string, MonitoredDevice>>(file, JsonSerializerOptions.Web) ?? [];
            // The gateway and access point are pinged here too, with fresher results.
            return ([.. devices.Where(d => d.Value.Status == "Down" && d.Value.Address is not (HomeNetworkProfile.Gateway or HomeNetworkProfile.AccessPoint))
                    .Select(d => new AwayDevice(d.Key, d.Value.Address, d.Value.Since.ToLocalTime(), true))],
                devices.Count > 0 ? devices.Values.Max(d => d.LastRun).ToLocalTime() : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return ([], null); } // also mid-write
    }

    private sealed class PingHistory
    {
        private const int Capacity = 60, LostInARowIsDown = 3;
        private readonly Queue<double?> _samples = new();
        private int _lostInARow;
        private DateTime _firstLost;

        public PingReading Add(double? ms)
        {
            _samples.Enqueue(ms);
            if (_samples.Count > Capacity) _samples.Dequeue();
            if (ms is not null) _lostInARow = 0;
            else if (_lostInARow++ == 0) _firstLost = DateTime.Now;
            return new(ms, _samples.Average(), 100.0 * _samples.Count(s => s is null) / _samples.Count, _samples.Count,
                _lostInARow >= LostInARowIsDown ? _firstLost : null);
        }
    }
}

internal sealed class SignInRefusedException : Exception;

/// <summary>Session API of the self-hosted UniFi Network Application. Issues GET requests only, apart from the sign-in.</summary>
internal sealed class UniFiController
{
    private static readonly JsonSerializerOptions Json = new() { NumberHandling = JsonNumberHandling.AllowReadingFromString };
    private readonly HttpClient _http = new(new HttpClientHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false, // credentials go to this endpoint only
        ServerCertificateCustomValidationCallback = (request, _, _, errors) => errors == System.Net.Security.SslPolicyErrors.None
            || request.RequestUri is { } uri && uri.IsLoopback && uri.Port == HomeNetworkProfile.Controller.Port,
    }) { BaseAddress = HomeNetworkProfile.Controller, Timeout = TimeSpan.FromSeconds(10) };
    private bool _signedIn;

    // Only these fields are read. The controller also returns keys, which are never kept.
    private sealed record Reply<T>([property: JsonPropertyName("data")] T[] Data);
    private sealed record SystemInfo([property: JsonPropertyName("version")] string? Version);
    private sealed record Device(
        [property: JsonPropertyName("type")] string? Type, [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("model")] string? Model, [property: JsonPropertyName("ip")] string? Ip,
        [property: JsonPropertyName("displayable_version")] string? Firmware, [property: JsonPropertyName("upgradable")] bool? Upgradable,
        [property: JsonPropertyName("state")] int State, [property: JsonPropertyName("last_seen")] long? LastSeen,
        [property: JsonPropertyName("uptime")] double? Uptime, [property: JsonPropertyName("general_temperature")] double? Temperature,
        [property: JsonPropertyName("system-stats")] Load? Load, [property: JsonPropertyName("uplink")] Uplink? Uplink,
        [property: JsonPropertyName("radio_table_stats")] Radio[]? Radios);
    private sealed record Load([property: JsonPropertyName("cpu")] double? Cpu, [property: JsonPropertyName("mem")] double? Memory);
    private sealed record Uplink([property: JsonPropertyName("speed")] int? Speed,
        [property: JsonPropertyName("rx_bytes-r")] double? Received, [property: JsonPropertyName("tx_bytes-r")] double? Sent);
    private sealed record Radio([property: JsonPropertyName("radio")] string? Band, [property: JsonPropertyName("channel")] int? Channel,
        [property: JsonPropertyName("bw")] int? Width, [property: JsonPropertyName("num_sta")] int? Clients, [property: JsonPropertyName("cu_total")] double? Airtime);
    private sealed record Client(
        [property: JsonPropertyName("mac")] string? Mac, [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("hostname")] string? Hostname, [property: JsonPropertyName("oui")] string? Maker,
        [property: JsonPropertyName("ip")] string? Ip, [property: JsonPropertyName("last_ip")] string? LastIp,
        [property: JsonPropertyName("is_wired")] bool? Wired, [property: JsonPropertyName("radio")] string? Band,
        [property: JsonPropertyName("signal")] int? Signal, [property: JsonPropertyName("last_seen")] long? LastSeen,
        // Counted at the access point: what it transmits, the client downloads.
        [property: JsonPropertyName("tx_bytes-r")] double? DownBps, [property: JsonPropertyName("rx_bytes-r")] double? UpBps,
        [property: JsonPropertyName("tx_bytes")] double? Down, [property: JsonPropertyName("rx_bytes")] double? Up)
    {
        public string Label => new[] { Name, Hostname, Maker }.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "Unnamed device";
    }

    public async Task<ControllerReading> Read()
    {
        if (!_signedIn) await SignIn();
        try { return await ReadAll(); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized) // session expired or controller restarted
        {
            _signedIn = false;
            await SignIn();
            return await ReadAll();
        }
    }

    private async Task SignIn()
    {
        var file = File.ReadLines(HomeNetworkProfile.CredentialsFile).Select(l => l.Trim()).Where(l => !l.StartsWith('#') && l.Contains('='))
            .Select(l => l.Split('=', 2)).ToDictionary(p => p[0].Trim(), p => p[1].Trim().Trim('"', '\''));
        using var reply = await _http.PostAsJsonAsync("/api/login", new { username = file["UNIFI_USERNAME"], password = file["UNIFI_PASSWORD"] });
        // A wrong password is a 400 here, and too many attempts a 429. A starting controller answers 404 or 503.
        if (reply.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            throw new SignInRefusedException();
        reply.EnsureSuccessStatusCode();
        _signedIn = true;
    }

    private async Task<T[]> Get<T>(string path) =>
        (await _http.GetFromJsonAsync<Reply<T>>($"/api/s/{HomeNetworkProfile.Site}/{path}", Json))?.Data ?? throw new JsonException();

    private async Task<ControllerReading> ReadAll()
    {
        var system = await Get<SystemInfo>("stat/sysinfo");
        var devices = await Get<Device>("stat/device");
        var clients = await Get<Client>("stat/sta");
        var known = await Get<Client>($"stat/alluser?within={HomeNetworkProfile.AwayWithinHours}");
        var connected = clients.Select(c => c.Mac).ToHashSet();
        return new(DateTime.Now, system.FirstOrDefault()?.Version ?? "",
            devices.FirstOrDefault(d => d.Type == "uap") is { } ap ? ToReading(ap) : null,
            [.. clients.Select(c => new ClientReading(c.Label, c.Ip ?? c.LastIp ?? "", c.Wired == true ? "Wired" : Band(c.Band),
                c.Wired == true ? null : c.Signal, c.DownBps ?? 0, c.UpBps ?? 0, (c.Down ?? 0) + (c.Up ?? 0)))],
            [.. known.Where(c => !connected.Contains(c.Mac)).Select(c => new AwayDevice(c.Label, c.LastIp ?? "", Local(c.LastSeen), false))
                .OrderByDescending(d => d.Since)]);
    }

    private static AccessPointReading ToReading(Device d) => new(d.Name ?? d.Model ?? "Access point", d.Model ?? "", d.Firmware ?? "", d.Upgradable == true,
        d.Ip ?? "", StateName(d.State), d.State == 1, Local(d.LastSeen), TimeSpan.FromSeconds(d.Uptime ?? 0), d.Load?.Cpu, d.Load?.Memory, d.Temperature,
        d.Uplink?.Received ?? 0, d.Uplink?.Sent ?? 0, d.Uplink?.Speed ?? 0,
        [.. (d.Radios ?? []).Select(r => new RadioReading(Band(r.Band), r.Channel ?? 0, r.Width ?? 0, r.Clients ?? 0, r.Airtime ?? 0))
            .OrderBy(r => r.Band, StringComparer.Ordinal)]);

    private static DateTime Local(long? unixSeconds) => DateTimeOffset.FromUnixTimeSeconds(unixSeconds ?? 0).LocalDateTime;
    private static string Band(string? radio) => radio switch { "ng" => "2.4 GHz", "na" => "5 GHz", "6e" => "6 GHz", _ => radio ?? "" };
    private static string StateName(int state) => state switch
    {
        0 => "Offline", 1 => "Online", 2 => "Pending", 4 => "Updating", 5 => "Provisioning", 6 => "Not reporting", 7 => "Adopting",
        9 => "Adoption failed", 10 => "Isolated", _ => $"State {state}",
    };
}
