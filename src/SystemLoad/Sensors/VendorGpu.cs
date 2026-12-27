using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SystemLoad.Sensors;

internal readonly record struct VendorReading(
    double? Load, double? TempC, double? HotSpotC, double? MemoryTempC, double? Watts, double? LimitWatts,
    double? Mhz, double? FanRpm, double? FanPercent);

internal interface IVendorGpu : IDisposable { VendorReading Read(); }

/// <summary>RTX 3060 through NVML, which ships with the driver. No elevation needed.</summary>
internal sealed unsafe partial class Nvml : IVendorGpu
{
    private const string Dll = "nvml.dll";
    private readonly nint _device;

    [StructLayout(LayoutKind.Sequential)] private struct Util { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] private struct FanInfo { public uint Version, Fan, Rpm; }

    public Nvml()
    {
        Check(nvmlInit_v2());
        Check(nvmlDeviceGetHandleByIndex_v2(0, out _device));
    }

    public VendorReading Read()
    {
        var fan = new FanInfo { Version = (uint)sizeof(FanInfo) | (1u << 24) };
        return new(
            nvmlDeviceGetUtilizationRates(_device, out var u) == 0 ? u.Gpu : null,
            nvmlDeviceGetTemperature(_device, 0, out var t) == 0 ? t : null,
            null, null,
            nvmlDeviceGetPowerUsage(_device, out var mw) == 0 ? mw / 1000.0 : null,
            nvmlDeviceGetEnforcedPowerLimit(_device, out var lim) == 0 ? lim / 1000.0 : null,
            nvmlDeviceGetClockInfo(_device, 0, out var mhz) == 0 ? mhz : null,
            nvmlDeviceGetFanSpeedRPM(_device, ref fan) == 0 ? fan.Rpm : null,
            nvmlDeviceGetFanSpeed(_device, out var pct) == 0 ? pct : null);
    }

    public void Dispose() => nvmlShutdown();

    private static void Check(int rc)
    {
        if (rc != 0) throw new InvalidOperationException($"NVML error {rc}");
    }

    [LibraryImport(Dll)] private static partial int nvmlInit_v2();
    [LibraryImport(Dll)] private static partial int nvmlShutdown();
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetHandleByIndex_v2(uint i, out nint device);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetUtilizationRates(nint d, out Util u);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetTemperature(nint d, int sensor, out uint t);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetPowerUsage(nint d, out uint mw);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetEnforcedPowerLimit(nint d, out uint mw);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetClockInfo(nint d, int type, out uint mhz);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetFanSpeed(nint d, out uint pct);
    [LibraryImport(Dll)] private static partial int nvmlDeviceGetFanSpeedRPM(nint d, ref FanInfo info);
}

/// <summary>R9700 through ADL's PMLog query, which ships with the driver. No elevation needed.</summary>
internal sealed unsafe partial class Adl : IVendorGpu
{
    // ADL_PMLOG_SENSORS indices from the ADL SDK's adl_defines.h.
    private const int GfxClock = 1, TempEdge = 8, TempMemory = 9, FanRpm = 14, FanPercent = 15,
        ActivityGfx = 19, TempHotSpot = 27, BoardPower = 73; // the R9700 does not report ASIC power (23)

    private const string Dll = "atiadlxx.dll";
    private readonly nint _context;
    private readonly int _adapter = -1;
    // ADL reports activity at an instant, which swings widely on a bursty load, so average many readings per sample.
    private readonly Lock _gate = new();
    private readonly Timer _poll;
    private double _activitySum;
    private int _activityCount;

    [StructLayout(LayoutKind.Sequential)]
    private struct PmLog { public int Size; public fixed int Sensors[512]; } // 256 pairs of (supported, value)

    public Adl()
    {
        // 0 = include adapters without a display attached, which is how the R9700 runs.
        var rc = ADL2_Main_Control_Create(&Alloc, 0, out _context);
        if (rc != 0) throw new InvalidOperationException($"ADL error {rc}");
        ADL2_Adapter_NumberOfAdapters_Get(_context, out var count);
        PmLog log;
        for (var i = 0; i < count && _adapter < 0; i++)
            if (ADL2_New_QueryPMLogData_Get(_context, i, &log) == 0 && Sensor(&log, TempEdge) is not null)
                _adapter = i;
        if (_adapter < 0) throw new InvalidOperationException($"ADL found no readable adapter among {count}");
        _poll = new(_ => PollActivity(), null, 0, 100);
    }

    private void PollActivity()
    {
        PmLog log;
        lock (_gate)
        {
            if (_disposed || ADL2_New_QueryPMLogData_Get(_context, _adapter, &log) != 0) return;
            if (Sensor(&log, ActivityGfx) is not { } v) return;
            _activitySum += v;
            _activityCount++;
        }
    }

    public VendorReading Read()
    {
        PmLog log;
        double? activity;
        lock (_gate)
        {
            if (ADL2_New_QueryPMLogData_Get(_context, _adapter, &log) != 0) return default;
            activity = _activityCount > 0 ? _activitySum / _activityCount : Sensor(&log, ActivityGfx);
            (_activitySum, _activityCount) = (0, 0);
        }
        return new(activity, Sensor(&log, TempEdge), Sensor(&log, TempHotSpot),
            Sensor(&log, TempMemory), Sensor(&log, BoardPower), null, Sensor(&log, GfxClock),
            Sensor(&log, FanRpm), Sensor(&log, FanPercent));
    }

    /// <summary>All supported sensors, for --sensors diagnostics.</summary>
    public IEnumerable<(int Id, int Value)> Raw()
    {
        PmLog log;
        var list = new List<(int, int)>();
        if (ADL2_New_QueryPMLogData_Get(_context, _adapter, &log) == 0)
            for (var i = 0; i < 256; i++)
                if (log.Sensors[i * 2] != 0) list.Add((i, log.Sensors[i * 2 + 1]));
        return list;
    }

    private static double? Sensor(PmLog* log, int id) => log->Sensors[id * 2] != 0 ? log->Sensors[id * 2 + 1] : null;

    private bool _disposed;
    public void Dispose()
    {
        _poll.Dispose();
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            ADL2_Main_Control_Destroy(_context);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Alloc(int size) => Marshal.AllocCoTaskMem(size);

    [LibraryImport(Dll)]
    private static partial int ADL2_Main_Control_Create(delegate* unmanaged[Stdcall]<int, nint> alloc, int connectedOnly, out nint context);
    [LibraryImport(Dll)] private static partial int ADL2_Main_Control_Destroy(nint context);
    [LibraryImport(Dll)] private static partial int ADL2_Adapter_NumberOfAdapters_Get(nint context, out int count);
    [LibraryImport(Dll)] private static partial int ADL2_New_QueryPMLogData_Get(nint context, int adapter, PmLog* log);
}
