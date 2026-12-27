using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SystemLoad.Sensors;

/// <summary>
/// Listens to the status report the NZXT Kraken broadcasts over USB HID. Read-only: NZXT CAM stays in
/// control of the pump, and both programs receive every report.
/// </summary>
internal sealed unsafe partial class Kraken : IDisposable
{
    private const string DeviceId = "vid_1e71&pid_2007";
    private const byte StatusReport = 0x75;
    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(10);
    private volatile bool _stop;
    private sealed record Status(double LiquidC, int PumpRpm, long Ticks);
    private volatile Status? _last;

    public Kraken() => new Thread(Listen) { IsBackground = true, Name = "Kraken" }.Start();

    public LiquidReading? Read() =>
        _last is { } s && Environment.TickCount64 - s.Ticks < MaxAge.TotalMilliseconds ? new(s.LiquidC, s.PumpRpm) : null;

    private void Listen()
    {
        var report = new byte[64];
        while (!_stop)
        {
            try
            {
                if (FindDevice() is { } path)
                {
                    using var device = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 0);
                    while (!_stop)
                    {
                        var n = device.Read(report);
                        if (n < 20 || report[0] != StatusReport) continue;
                        var liquid = report[15] + report[16] / 10.0;
                        if (liquid is > 0 and < 100)
                            _last = new(liquid, BinaryPrimitives.ReadUInt16LittleEndian(report.AsSpan(17)), Environment.TickCount64);
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // unplugged or busy; try again
            Thread.Sleep(5000);
        }
    }

    private static string? FindDevice()
    {
        var hid = new Guid("4d1e55b2-f16f-11cf-88cb-001111000030");
        if (CM_Get_Device_Interface_List_SizeW(out var length, hid, 0, 0) != 0 || length == 0) return null;
        var buffer = new char[length];
        fixed (char* p = buffer)
            if (CM_Get_Device_Interface_ListW(hid, 0, p, length, 0) != 0) return null;
        return new string(buffer).Split('\0').FirstOrDefault(x => x.Contains(DeviceId, StringComparison.OrdinalIgnoreCase));
    }

    public void Dispose() => _stop = true;

    [LibraryImport("cfgmgr32.dll")]
    private static partial int CM_Get_Device_Interface_List_SizeW(out uint length, in Guid cls, nint device, uint flags);
    [LibraryImport("cfgmgr32.dll")]
    private static partial int CM_Get_Device_Interface_ListW(in Guid cls, nint device, char* buffer, uint length, uint flags);
}

/// <summary>Asks Windows for a drive's own temperature and limits. Needs no elevation. Some drives do not answer.</summary>
internal static unsafe partial class DriveTemperature
{
    private const uint QueryProperty = 0x2D1400;
    private const int DeviceTemperature = 52;
    private const short NotReported = short.MinValue;

    public static DriveTemp? Read(string letter)
    {
        using var volume = CreateFileW(@"\\.\" + letter, 0, 3 /* share read and write */, 0, 3 /* open existing */, 0, 0);
        if (volume.IsInvalid) return null;
        var query = stackalloc int[3] { DeviceTemperature, 0, 0 };
        var data = stackalloc byte[512];
        if (!DeviceIoControl(volume, QueryProperty, query, 12, data, 512, out var size, 0) || size < 40) return null;
        // STORAGE_TEMPERATURE_DATA_DESCRIPTOR; the first sensor is the drive's overall temperature.
        short critical = *(short*)(data + 8), warning = *(short*)(data + 10), now = *(short*)(data + 26);
        if (*(ushort*)(data + 12) == 0 || now == NotReported) return null;
        double warn = warning != NotReported ? warning : critical != NotReported ? critical - 5 : 60;
        double crit = critical != NotReported ? critical : warn + 5;
        return new(letter, now, new(warn, crit));
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle h, uint code, void* input, uint inputSize, void* output, uint outputSize, out uint returned, nint overlapped);
}
