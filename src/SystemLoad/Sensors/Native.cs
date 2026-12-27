using System.Runtime.InteropServices;

namespace SystemLoad.Sensors;

internal static unsafe partial class Native
{
    public const int SystemProcessInformation = 5, SystemProcessorPerformanceInformation = 8;
    public const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    public const int ProcessCommandLineInformation = 60;

    [StructLayout(LayoutKind.Sequential)]
    public struct UnicodeString { public ushort Length, MaxLength; public char* Buffer; }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessInfo
    {
        public uint NextEntryOffset, Threads;
        public long PrivateWorkingSet;
        public uint HardFaults, ThreadHighWater;
        public ulong Cycles;
        public long CreateTime, UserTime, KernelTime;
        public UnicodeString ImageName;
        public int BasePriority;
        public nint Pid, ParentPid;
        public uint Handles, Session;
        public nuint UniqueKey, PeakVirtual, Virtual;
        public uint PageFaults;
        public nuint PeakWorkingSet, WorkingSet, PeakPaged, Paged, PeakNonPaged, NonPaged, Pagefile, PeakPagefile, PrivatePages;
        public long ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessorTimes { public long Idle, Kernel, User, Dpc, Interrupt; public uint Interrupts, Pad; }

    [StructLayout(LayoutKind.Sequential)]
    public struct PerformanceInfo
    {
        public uint Size;
        public nuint CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache,
            KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public uint Handles, Processes, Threads;
    }

    [LibraryImport("ntdll.dll")] public static partial int NtQuerySystemInformation(int cls, void* buffer, uint size, out uint needed);
    [LibraryImport("ntdll.dll")] public static partial int NtQueryInformationProcess(nint process, int cls, void* buffer, uint size, out uint needed);
    [LibraryImport("kernel32.dll")] public static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CloseHandle(nint handle);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool QueryFullProcessImageNameW(nint process, uint flags, char* path, ref uint length);
    [LibraryImport("kernel32.dll")] public static partial nint LocalFree(nint p);
    [LibraryImport("kernel32.dll", EntryPoint = "K32GetPerformanceInfo")]
    [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetPerformanceInfo(out PerformanceInfo info, uint size);
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CommandLineToArgvW(string line, out int count);
    [LibraryImport("dwmapi.dll")] public static partial int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);
}
