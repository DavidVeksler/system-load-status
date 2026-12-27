namespace SystemLoad.Sensors;

public sealed record CpuReading(double Load, double[] Threads, double Mhz, double? TempC, double? Watts);

public sealed record GpuReading(
    GpuProfile Profile, double Load, double? TempC, double? HotSpotC, double? MemoryTempC,
    double? Watts, double? LimitWatts, double? Mhz, double? FanRpm, double? FanPercent,
    double VramUsed, double VramTotal, IReadOnlyDictionary<string, double> Engines);

public sealed record LiquidReading(double TempC, int PumpRpm);
public sealed record DriveTemp(string Letter, double TempC, Limits Limits);
public sealed record MemoryReading(double Used, double Total, double Commit, double CommitLimit, double VmBytes);
public sealed record DriveReading(string Letter, string Label, double Free, double Total, double ReadBps, double WriteBps, double Active);
public sealed record NetReading(string Name, long LinkBps, double DownBps, double UpBps);

public sealed record ProcReading(int Pid, string Name, string Detail, double Cpu, double[] Gpu, double[] Vram, double Ram, double IoBps,
    int ParentPid = 0, long Created = 0);

public sealed record Snapshot(
    DateTime Time, CpuReading Cpu, GpuReading[] Gpus, MemoryReading Memory, DriveReading[] Drives,
    NetReading[] Networks, ProcReading[] Processes, TimeSpan Uptime, LiquidReading? Liquid, DriveTemp[] DriveTemps, string[] Problems)
{
    public AgentReading? Agents { get; init; }
}
