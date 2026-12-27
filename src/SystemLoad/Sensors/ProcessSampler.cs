using System.IO;
using System.Runtime.InteropServices;

namespace SystemLoad.Sensors;

/// <summary>Reads every process with one system call, including those owned by other users.</summary>
internal sealed unsafe class ProcessSampler
{
    public readonly record struct Usage(int Pid, string Name, string Detail, double Cpu, double Ram, double IoBps, int ParentPid, long Created);
    private readonly record struct Prior(long Created, long CpuTime, long Io, string Detail);

    private byte[] _buffer = new byte[2 << 20];
    private Dictionary<int, Prior> _prior = [];
    private long _priorTicks;

    public List<Usage> Read()
    {
        int rc;
        while (true)
        {
            fixed (byte* p = _buffer)
                rc = Native.NtQuerySystemInformation(Native.SystemProcessInformation, p, (uint)_buffer.Length, out var needed) is var r
                     && r == Native.StatusInfoLengthMismatch ? Grow(needed) : r;
            if (rc != Native.StatusInfoLengthMismatch) break;
        }
        if (rc != 0) throw new InvalidOperationException($"Process list: 0x{rc:X8}");

        var now = Environment.TickCount64;
        var seconds = _priorTicks == 0 ? 0 : (now - _priorTicks) / 1000.0;
        var next = new Dictionary<int, Prior>(_prior.Count + 32);
        var list = new List<Usage>(_prior.Count + 32);
        fixed (byte* start = _buffer)
        {
            var at = start;
            while (true)
            {
                var info = (Native.ProcessInfo*)at;
                var pid = (int)info->Pid;
                if (pid != 0) // PID 0 is the idle process
                {
                    var name = new string(info->ImageName.Buffer, 0, info->ImageName.Length / 2);
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
                    long cpu = info->UserTime + info->KernelTime, io = info->ReadBytes + info->WriteBytes;
                    double cpuPct = 0, ioBps = 0;
                    string detail;
                    if (_prior.TryGetValue(pid, out var was) && was.Created == info->CreateTime)
                    {
                        detail = was.Detail;
                        if (seconds > 0)
                        {
                            cpuPct = Math.Max(0, (cpu - was.CpuTime) / 1e7 / seconds / Environment.ProcessorCount * 100);
                            ioBps = Math.Max(0, (io - was.Io) / seconds);
                        }
                    }
                    else detail = ProcessLabel.Describe(pid, name);
                    next[pid] = new(info->CreateTime, cpu, io, detail);
                    // VM memory (vmmem) is not counted as private working set.
                    var ram = name.StartsWith("vmmem", StringComparison.OrdinalIgnoreCase)
                        ? (double)info->WorkingSet : info->PrivateWorkingSet;
                    list.Add(new(pid, name, detail, cpuPct, ram, ioBps, (int)info->ParentPid, info->CreateTime));
                }
                if (info->NextEntryOffset == 0) break;
                at += info->NextEntryOffset;
            }
        }
        _prior = next;
        _priorTicks = now;
        return list;
    }

    private int Grow(uint needed)
    {
        _buffer = new byte[needed + (256 << 10)];
        return Native.StatusInfoLengthMismatch;
    }
}

/// <summary>
/// Says which script or output file a generic host process is working on. Only a file or module name is
/// kept, never the full command line, because arguments can carry secrets.
/// </summary>
internal static unsafe class ProcessLabel
{
    private static readonly string[] ScriptExtensions = [".py", ".js", ".mjs", ".cjs", ".ts", ".ps1", ".sh", ".dll", ".jar"];
    private static readonly string[] Hosts = ["python", "pythonw", "node", "pwsh", "powershell", "bash", "dotnet", "java"];

    public static string Describe(int pid, string name)
    {
        if (name.StartsWith("vmmem", StringComparison.OrdinalIgnoreCase))
            return name.Contains("WSL", StringComparison.OrdinalIgnoreCase) ? "WSL2 and Docker" : "Hyper-V guest";
        var media = name.Equals("ffmpeg", StringComparison.OrdinalIgnoreCase);
        if (!media && !Hosts.Contains(name, StringComparer.OrdinalIgnoreCase)) return "";
        return FromArguments(Arguments(pid), media);
    }

    public static string FromArguments(string[] args, bool media)
    {
        if (media)
        {
            // ffmpeg's output is the last argument. When that is a pipe or URL, name the first file input instead.
            if (args.Length > 1 && IsFile(args[^1])) return Leaf(args[^1]);
            for (var i = 1; i + 1 < args.Length; i++)
                if (args[i] == "-i" && IsFile(args[i + 1])) return Leaf(args[i + 1]);
            return "";
        }
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "-m" && i + 1 < args.Length) return args[i + 1];
            if (args[i] is "-c" or "-e" or "-Command" or "-EncodedCommand") return "";
            if (!args[i].StartsWith('-') && ScriptExtensions.Contains(Path.GetExtension(args[i]).ToLowerInvariant())) return Leaf(args[i]);
        }
        return "";
    }

    private static bool IsFile(string s) => s.Length > 1 && !s.StartsWith('-') && !s.StartsWith("pipe:")
        && !s.Contains("://") && !s.Contains('=') && Path.HasExtension(s);

    private static string Leaf(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];

    private static string[] Arguments(int pid)
    {
        const uint queryLimited = 0x1000;
        var handle = Native.OpenProcess(queryLimited, false, pid);
        if (handle == 0) return [];
        try
        {
            var buffer = new byte[66 * 1024];
            string line;
            fixed (byte* p = buffer)
            {
                if (Native.NtQueryInformationProcess(handle, Native.ProcessCommandLineInformation, p, (uint)buffer.Length, out _) != 0) return [];
                var s = (Native.UnicodeString*)p;
                line = new string(s->Buffer, 0, s->Length / 2);
            }
            if (line.Length == 0) return [];
            var argv = Native.CommandLineToArgvW(line, out var count);
            if (argv == 0) return [];
            var args = new string[count];
            for (var i = 0; i < count; i++) args[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * nint.Size)) ?? "";
            Native.LocalFree(argv);
            return args;
        }
        finally { Native.CloseHandle(handle); }
    }
}
