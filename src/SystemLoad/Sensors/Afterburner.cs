using System.IO;
using System.IO.MemoryMappedFiles;

namespace SystemLoad.Sensors;

/// <summary>
/// CPU temperature and package power need a kernel driver. MSI Afterburner already runs one and
/// publishes its readings in shared memory, so this app can stay unelevated.
/// </summary>
internal static class Afterburner
{
    private const uint Signature = 0x4D41484D; // 'MAHM'
    private const uint CpuTemperature = 0x80, CpuPower = 0x100, WholePackage = 0xFFFFFFFF;
    private const int DataOffset = 1300, GpuOffset = 1316, IdOffset = 1320;
    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(15);

    public static (double? TempC, double? Watts) ReadCpu()
    {
        try
        {
            using var map = MemoryMappedFile.OpenExisting("MAHMSharedMemory", MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            if (view.ReadUInt32(0) != Signature) return default;
            uint header = view.ReadUInt32(8), count = view.ReadUInt32(12), size = view.ReadUInt32(16);
            if (DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(view.ReadUInt32(20)) > MaxAge) return default;

            double? temp = null, watts = null;
            for (uint i = 0; i < count; i++)
            {
                long at = header + (long)i * size;
                if (view.ReadUInt32(at + GpuOffset) != WholePackage) continue;
                var value = view.ReadSingle(at + DataOffset);
                if (value is <= 0 or > 1000) continue; // Afterburner writes FLT_MAX for "no data"
                switch (view.ReadUInt32(at + IdOffset))
                {
                    case CpuTemperature: temp = value; break;
                    case CpuPower: watts = value; break;
                }
            }
            return (temp, watts);
        }
        catch (Exception e) when (e is FileNotFoundException or UnauthorizedAccessException or IOException)
        {
            return default;
        }
    }
}
