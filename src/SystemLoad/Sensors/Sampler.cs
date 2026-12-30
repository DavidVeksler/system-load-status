using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;

namespace SystemLoad.Sensors;

/// <summary>Owns every sensor source and turns them into one Snapshot per call. Not thread-safe.</summary>
public sealed unsafe class Sampler : IDisposable
{
    private sealed record Gpu(GpuProfile Profile, Dxgi.Adapter? Adapter, IVendorGpu? Vendor);

    private readonly Pdh _pdh = new();
    private readonly nint _engine, _processVram, _adapterVram, _diskRead, _diskWrite, _diskIdle, _cpuPerformance;
    private readonly Gpu[] _gpus;
    private readonly ProcessSampler _processes = new();
    private readonly AgentTracker _agents = new();
    private readonly Kraken _kraken = new();
    private DriveTemp[] _driveTemps = [];
    private long _driveTempsAt = long.MinValue / 2;
    private readonly List<string> _startupProblems = [];
    private Native.ProcessorTimes[] _priorCpu = [];
    private NetworkInterface[] _nics = [];
    private DateTime _nicsRefreshed;
    private readonly Dictionary<string, (long Down, long Up, long Ticks)> _priorNet = [];

    public Sampler()
    {
        _engine = _pdh.Add(@"\GPU Engine(*)\Utilization Percentage");
        _processVram = _pdh.Add(@"\GPU Process Memory(*)\Dedicated Usage");
        _adapterVram = _pdh.Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
        _diskRead = _pdh.Add(@"\LogicalDisk(*)\Disk Read Bytes/sec");
        _diskWrite = _pdh.Add(@"\LogicalDisk(*)\Disk Write Bytes/sec");
        _diskIdle = _pdh.Add(@"\LogicalDisk(*)\% Idle Time");
        _cpuPerformance = _pdh.Add(@"\Processor Information(_Total)\% Processor Performance");

        var adapters = Dxgi.Enumerate();
        _gpus =
        [
            Open(MachineProfile.Radeon, () => new Adl()),
            Open(MachineProfile.GeForce, () => new Nvml()),
        ];
        Sample(); // primes the rate counters

        Gpu Open(GpuProfile profile, Func<IVendorGpu> connect)
        {
            // DXGI can list one card several times (once per session or display); the first has the live LUID.
            var adapter = adapters.FirstOrDefault(a => a.VendorId == profile.VendorId);
            if (adapter is null) _startupProblems.Add($"{profile.Name} not found");
            try { return new(profile, adapter, connect()); }
            catch (Exception e) when (e is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
            {
                _startupProblems.Add($"{profile.Name} sensors: {e.Message}");
                return new(profile, adapter, null);
            }
        }
    }

    public Snapshot Sample()
    {
        Timings.Clear();
        Time("pdh collect", () => { _pdh.Collect(); return 0; });
        var problems = new List<string>(_startupProblems);
        var cpu = Time("cpu", ReadCpu);
        if (cpu.TempC is null) problems.Add("CPU temperature and power need MSI Afterburner running");
        var (gpus, gpuByPid, vramByPid) = Time("gpus", ReadGpus);
        var usages = Time("processes", _processes.Read);
        var processes = usages.Select(u => new ProcReading(u.Pid, u.Name, u.Detail, u.Cpu,
            gpuByPid.GetValueOrDefault(u.Pid) ?? new double[_gpus.Length],
            vramByPid.GetValueOrDefault(u.Pid) ?? new double[_gpus.Length], u.Ram, u.IoBps, u.ParentPid, u.Created)).ToArray();
        var agents = Time("agents", () => _agents.Read(processes));
        var drives = Time("drives", ReadDrives);
        if (Environment.TickCount64 - _driveTempsAt > 10_000) // drives warm slowly, and each query goes to the hardware
        {
            _driveTemps = Time("drive temps", () => drives.Select(d => DriveTemperature.Read(d.Letter)).OfType<DriveTemp>().ToArray());
            _driveTempsAt = Environment.TickCount64;
        }
        return new(DateTime.Now, cpu, gpus, ReadMemory(usages), drives, Time("network", ReadNetworks), processes,
            TimeSpan.FromMilliseconds(Environment.TickCount64), _kraken.Read(), _driveTemps, [.. problems]) { Agents = agents };
    }

    /// <summary>Milliseconds spent per stage of the last sample, for --dump.</summary>
    internal Dictionary<string, double> Timings { get; } = [];

    private T Time<T>(string stage, Func<T> read)
    {
        var start = Stopwatch.GetTimestamp();
        var result = read();
        Timings[stage] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return result;
    }

    internal IVendorGpu? Vendor(int i) => _gpus[i].Vendor;

    private CpuReading ReadCpu()
    {
        var now = new Native.ProcessorTimes[Environment.ProcessorCount];
        fixed (Native.ProcessorTimes* p = now)
            Native.NtQuerySystemInformation(Native.SystemProcessorPerformanceInformation, p,
                (uint)(now.Length * sizeof(Native.ProcessorTimes)), out _);
        var threads = new double[now.Length];
        if (_priorCpu.Length == now.Length)
            for (var i = 0; i < now.Length; i++)
            {
                double total = now[i].Kernel + now[i].User - _priorCpu[i].Kernel - _priorCpu[i].User; // Kernel includes idle
                double idle = now[i].Idle - _priorCpu[i].Idle;
                threads[i] = total > 0 ? Math.Clamp(100 * (1 - idle / total), 0, 100) : 0;
            }
        _priorCpu = now;
        var performance = _pdh.Read(_cpuPerformance);
        var (temp, watts) = Afterburner.ReadCpu();
        return new(threads.Average(), threads,
            performance.Count > 0 ? performance[0].Value / 100 * MachineProfile.CpuBaseMhz : 0, temp, watts);
    }

    private (GpuReading[], Dictionary<int, double[]>, Dictionary<int, double[]>) ReadGpus()
    {
        // Counter instances look like pid_1234_luid_0x00000000_0x00011C68_phys_0_eng_3_engtype_VideoEncode.
        var perEngine = new Dictionary<(int Gpu, string Engine), (string Type, double Sum)>();
        var perPid = new Dictionary<int, double[]>();
        foreach (var (name, value) in _pdh.Read(_engine))
        {
            var g = GpuOf(name);
            var typeAt = name.IndexOf("_engtype_", StringComparison.OrdinalIgnoreCase);
            var engineAt = name.IndexOf("_eng_", StringComparison.OrdinalIgnoreCase);
            if (g < 0 || typeAt < 0 || engineAt < 0) continue;
            var key = (g, name[engineAt..typeAt]);
            var type = EngineGroup(name[(typeAt + 9)..]);
            perEngine[key] = (type, perEngine.GetValueOrDefault(key).Sum + value);
            // Same rule as Task Manager: a process's GPU use is its busiest engine.
            if (value > 0) Slot(perPid, PidOf(name))[g] = Math.Max(Slot(perPid, PidOf(name))[g], Math.Min(value, 100));
        }
        var vram = new Dictionary<int, double[]>();
        foreach (var (name, value) in _pdh.Read(_processVram))
            if (GpuOf(name) is >= 0 and var g) Slot(vram, PidOf(name))[g] += value;
        var used = new double[_gpus.Length];
        foreach (var (name, value) in _pdh.Read(_adapterVram))
            if (GpuOf(name) is >= 0 and var g) used[g] += value;

        var readings = _gpus.Select((gpu, i) =>
        {
            var engines = perEngine.Where(e => e.Key.Gpu == i).GroupBy(e => e.Value.Type)
                .ToDictionary(t => t.Key, t => Math.Min(100, t.Max(e => e.Value.Sum)));
            var v = gpu.Vendor?.Read() ?? default;
            // Core load comes from the driver. Windows hides CUDA on the GeForce, and on the Radeon it can report a
            // stalled queue as 100% busy while the chip idles at a few watts. Windows is only the fallback.
            engines["Core"] = v.Load ?? Math.Max(engines.GetValueOrDefault("3D"), engines.GetValueOrDefault("Compute"));
            // Load is the busiest engine, so an NVENC or compute job is not hidden behind an idle 3D engine.
            var load = gpu.Profile.Engines.Where(e => e.Key is not ("3D" or "Compute"))
                .Max(e => engines.GetValueOrDefault(e.Key));
            return new GpuReading(gpu.Profile, load, v.TempC, v.HotSpotC, v.MemoryTempC, v.Watts, v.LimitWatts,
                v.Mhz, v.FanRpm, v.FanPercent, used[i], gpu.Adapter?.Vram ?? 0, engines);
        }).ToArray();
        return (readings, perPid, vram);

        int GpuOf(string name) => Array.FindIndex(_gpus,
            x => x.Adapter is { } a && name.Contains(a.LuidKey, StringComparison.OrdinalIgnoreCase));
        double[] Slot(Dictionary<int, double[]> map, int pid) =>
            map.TryGetValue(pid, out var a) ? a : map[pid] = new double[_gpus.Length];
    }

    private static int PidOf(string name)
    {
        var end = name.IndexOf('_', 4);
        return end > 4 && int.TryParse(name.AsSpan(4, end - 4), out var pid) ? pid : -1;
    }

    internal static string EngineGroup(string type)
    {
        bool Has(string s) => type.Contains(s, StringComparison.OrdinalIgnoreCase);
        return Has("encode") ? "Encode" : Has("decode") ? "Decode" : Has("codec") ? "Codec"
            : Has("compute") || Has("cuda") ? "Compute" : Has("copy") ? "Copy" : Has("3d") ? "3D" : "Other";
    }

    private static MemoryReading ReadMemory(List<ProcessSampler.Usage> processes)
    {
        Native.GetPerformanceInfo(out var p, (uint)sizeof(Native.PerformanceInfo));
        double page = p.PageSize;
        return new((p.PhysicalTotal - p.PhysicalAvailable) * page, p.PhysicalTotal * page, p.CommitTotal * page,
            p.CommitLimit * page, processes.Where(x => x.Name.StartsWith("vmmem", StringComparison.OrdinalIgnoreCase)).Sum(x => x.Ram));
    }

    private DriveReading[] ReadDrives()
    {
        var read = Map(_diskRead);
        var write = Map(_diskWrite);
        var idle = Map(_diskIdle);
        var drives = new List<DriveReading>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady || d.TotalSize < MachineProfile.MinDriveBytes) continue;
                var key = d.Name[..2];
                drives.Add(new(key, d.VolumeLabel, d.AvailableFreeSpace, d.TotalSize, read.GetValueOrDefault(key),
                    write.GetValueOrDefault(key), Math.Clamp(100 - idle.GetValueOrDefault(key, 100), 0, 100)));
            }
            catch (IOException) { } // unplugged between listing and reading
        }
        return [.. drives];

        Dictionary<string, double> Map(nint counter)
        {
            var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, value) in _pdh.Read(counter)) map[name] = value;
            return map;
        }
    }

    private NetReading[] ReadNetworks()
    {
        if (DateTime.UtcNow - _nicsRefreshed > TimeSpan.FromSeconds(15))
        {
            _nics = [.. NetworkInterface.GetAllNetworkInterfaces().Where(n =>
                n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211
                && n.OperationalStatus == OperationalStatus.Up
                && !MachineProfile.VirtualAdapterMarkers.Any(m => n.Description.Contains(m, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(n => n.Name)];
            _nicsRefreshed = DateTime.UtcNow;
        }
        var list = new List<NetReading>();
        foreach (var nic in _nics)
        {
            try
            {
                var s = nic.GetIPStatistics();
                var now = Environment.TickCount64;
                double down = 0, up = 0;
                if (_priorNet.TryGetValue(nic.Id, out var was) && now > was.Ticks)
                {
                    var seconds = (now - was.Ticks) / 1000.0;
                    down = Math.Max(0, (s.BytesReceived - was.Down) / seconds);
                    up = Math.Max(0, (s.BytesSent - was.Up) / seconds);
                }
                _priorNet[nic.Id] = (s.BytesReceived, s.BytesSent, now);
                list.Add(new(nic.Name, nic.Speed, down, up));
            }
            catch (NetworkInformationException) { _nicsRefreshed = default; } // adapter went away
        }
        return [.. list];
    }

    public void Dispose()
    {
        foreach (var g in _gpus) g.Vendor?.Dispose();
        _kraken.Dispose();
        _pdh.Dispose();
    }
}
