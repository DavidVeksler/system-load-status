using System.Runtime.InteropServices;

namespace SystemLoad.Sensors;

/// <summary>Thin wrapper over a PDH query. Counter paths are in English whatever the OS language.</summary>
internal sealed unsafe partial class Pdh : IDisposable
{
    private const uint FmtDouble = 0x200, NoCap100 = 0x8000, MoreData = 0x800007D2;
    private nint _query;
    private byte[] _buffer = new byte[64 * 1024];

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct Item
    {
        [FieldOffset(0)] public char* Name;
        [FieldOffset(8)] public uint Status;
        [FieldOffset(16)] public double Value;
    }

    public Pdh() => Check(PdhOpenQueryW(null, 0, out _query), "open query");

    public nint Add(string path)
    {
        Check(PdhAddEnglishCounterW(_query, path, 0, out var counter), path);
        return counter;
    }

    public void Collect() => Check(PdhCollectQueryData(_query), "collect");

    /// <summary>Returns valid instances. Rate counters return nothing until the second collection.</summary>
    public List<(string Name, double Value)> Read(nint counter)
    {
        var result = new List<(string, double)>();
        while (true)
        {
            var size = (uint)_buffer.Length;
            fixed (byte* p = _buffer)
            {
                var rc = PdhGetFormattedCounterArrayW(counter, FmtDouble | NoCap100, ref size, out var count, p);
                if (rc == MoreData)
                {
                    _buffer = new byte[size + 32 * 1024];
                    continue;
                }
                if (rc != 0) return result;
                var items = (Item*)p;
                for (var i = 0; i < count; i++)
                    if (items[i].Status is 0 or 1)
                        result.Add((new string(items[i].Name), items[i].Value));
                return result;
            }
        }
    }

    public void Dispose()
    {
        if (_query != 0) PdhCloseQuery(_query);
        _query = 0;
    }

    private static void Check(uint rc, string what)
    {
        if (rc != 0) throw new InvalidOperationException($"PDH {what}: 0x{rc:X8}");
    }

    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhOpenQueryW(string? source, nint user, out nint query);
    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhAddEnglishCounterW(nint query, string path, nint user, out nint counter);
    [LibraryImport("pdh.dll")] private static partial uint PdhCollectQueryData(nint query);
    [LibraryImport("pdh.dll")]
    private static partial uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, byte* items);
    [LibraryImport("pdh.dll")] private static partial uint PdhCloseQuery(nint query);
}
