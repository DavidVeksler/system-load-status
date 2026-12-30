namespace SystemLoad;

public enum Level { Normal, Warning, Critical }

/// <summary>A pair of limits. Set RisingIsBad to false for quantities such as free space.</summary>
public readonly record struct Limits(double Warn, double Crit, bool RisingIsBad = true)
{
    public Level Of(double? v) => v is not { } x ? Level.Normal
        : RisingIsBad ? (x >= Crit ? Level.Critical : x >= Warn ? Level.Warning : Level.Normal)
                      : (x <= Crit ? Level.Critical : x <= Warn ? Level.Warning : Level.Normal);
}

public sealed record GpuProfile(uint VendorId, string Name, Limits Core, Limits HotSpot, Limits Memory,
    (string Key, string Label)[] Engines);

/// <summary>Everything specific to this PC. Change hardware here.</summary>
public static class MachineProfile
{
    public const string CpuName = "Ryzen 9 5950X";
    public const string CpuRole = "16 cores, 32 threads";
    public const int ThreadsPerCcd = 16;
    public const double CpuBaseMhz = 3400;
    // The 5950X throttles at 90 C.
    public static readonly Limits CpuTemp = new(82, 88);

    // NZXT rates Kraken coolant to 60 C.
    public static readonly Limits Liquid = new(50, 57);

    public static readonly GpuProfile Radeon = new(0x1002, "Radeon AI PRO R9700",
        new(85, 95), new(98, 108), new(95, 105),
        [("Core", "Core"), ("3D", "3D"), ("Compute", "Compute"), ("Codec", "Video"), ("Copy", "Copy")]);
    public static readonly GpuProfile GeForce = new(0x10DE, "GeForce RTX 3060",
        new(80, 88), new(95, 105), new(95, 105),
        [("Core", "Core"), ("3D", "3D"), ("Encode", "Encode"), ("Decode", "Decode"), ("Copy", "Copy")]);

    public static readonly Limits Utilization = new(90, 98);
    public static readonly Limits Vram = new(0.90, 0.97);
    public static readonly Limits Ram = new(0.88, 0.95);
    public static readonly Limits Commit = new(0.85, 0.95);
    public static readonly Limits DiskFreeFraction = new(0.05, 0.025, RisingIsBad: false);

    /// <summary>Hides tiny USB volumes such as the 128 KB SidePulse dot.</summary>
    public const long MinDriveBytes = 1L << 30;

    public static readonly string[] VirtualAdapterMarkers = ["Hyper-V", "Virtual", "VPN", "TAP", "Loopback", "Bluetooth"];
}
