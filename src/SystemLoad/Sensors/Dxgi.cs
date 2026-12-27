using System.Runtime.InteropServices;

namespace SystemLoad.Sensors;

/// <summary>Maps each adapter's LUID (used by the Windows GPU counters) to its vendor and VRAM size.</summary>
internal static unsafe partial class Dxgi
{
    public sealed record Adapter(uint VendorId, ulong Vram, string LuidKey);

    [StructLayout(LayoutKind.Sequential)]
    private struct Desc
    {
        public fixed char Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideo, DedicatedSystem, Shared;
        public uint LuidLow;
        public int LuidHigh;
    }

    public static List<Adapter> Enumerate()
    {
        var found = new List<Adapter>();
        var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(iid, out var factory));
        var vt = *(void***)factory;
        for (uint i = 0; ; i++)
        {
            nint adapter;
            // Slot 7: IDXGIFactory::EnumAdapters
            if (((delegate* unmanaged<nint, uint, nint*, int>)vt[7])(factory, i, &adapter) != 0) break;
            var avt = *(void***)adapter;
            Desc d;
            // Slot 8: IDXGIAdapter::GetDesc
            if (((delegate* unmanaged<nint, Desc*, int>)avt[8])(adapter, &d) == 0)
                found.Add(new(d.VendorId, d.DedicatedVideo, $"luid_0x{d.LuidHigh:X8}_0x{d.LuidLow:X8}"));
            Marshal.Release(adapter);
        }
        Marshal.Release(factory);
        return found;
    }

    [LibraryImport("dxgi.dll")] private static partial int CreateDXGIFactory1(in Guid iid, out nint factory);
}
