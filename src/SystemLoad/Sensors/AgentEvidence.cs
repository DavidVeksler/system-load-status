using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SystemLoad.Sensors;

/// <summary>One Claude Code session, as Claude Code describes it in ~/.claude/sessions.</summary>
internal sealed record ClaudeSession(int Pid, long Created, string Id, string Title, string Folder, string Status);

/// <summary>
/// The session files Claude Code keeps per process. Only the identity and status fields are read. Files outlive their
/// process, so callers must match both PID and creation time.
/// </summary>
internal sealed class ClaudeSessions
{
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "sessions");
    private static readonly string DesktopFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude-code-sessions");
    private readonly Dictionary<string, (DateTime Written, ClaudeSession? Session)> _files = [];
    private long _readAt = long.MinValue / 2;

    public Dictionary<(int, long), ClaudeSession> ByProcess { get; private set; } = [];
    public Dictionary<string, ClaudeSession> ById { get; private set; } = [];

    public void Refresh()
    {
        if (Environment.TickCount64 - _readAt < 2000) return;
        _readAt = Environment.TickCount64;
        FileInfo[] files;
        try { files = new DirectoryInfo(Folder).GetFiles("*.json"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        foreach (var file in files)
        {
            if (_files.TryGetValue(file.Name, out var known) && known.Written == file.LastWriteTimeUtc) continue;
            try { _files[file.Name] = (file.LastWriteTimeUtc, Parse(file.FullName)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { } // being rewritten; next time
        }
        foreach (var gone in _files.Keys.Except(files.Select(f => f.Name)).ToArray()) _files.Remove(gone);
        ByProcess = [];
        ById = [];
        foreach (var s in _files.Values.Select(f => f.Session).OfType<ClaudeSession>().OrderBy(s => s.Created)) ByProcess[(s.Pid, s.Created)] = ById[s.Id] = s;
    }

    private static ClaudeSession? Parse(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var json = JsonDocument.Parse(stream);
        var r = json.RootElement;
        if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("pid", out var p) || !p.TryGetInt32(out var pid)) return null;
        return Text(r, "sessionId") is { Length: > 0 } id && long.TryParse(Text(r, "procStart"), out var created)
            ? new(pid, created, id, Text(r, "name"), Text(r, "cwd"), Text(r, "status")) : null;
    }

    private static string Text(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    /// <summary>Title and folder of a session whose process has exited, from the desktop app's own record of it.</summary>
    public static (string Title, string Folder) Ended(string hostId)
    {
        // The ID came from another process's memory and becomes a file name, so accept only the expected characters.
        if (hostId.Length is 0 or > 80 || !hostId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return ("", "");
        try
        {
            foreach (var account in Directory.EnumerateDirectories(DesktopFolder))
                foreach (var organization in Directory.EnumerateDirectories(account))
                {
                    var path = Path.Combine(organization, hostId + ".json");
                    if (!File.Exists(path)) continue;
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var json = JsonDocument.Parse(stream);
                    return (Text(json.RootElement, "title"), Text(json.RootElement, "cwd"));
                }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        return ("", "");
    }
}

/// <summary>What a process says about who started it. ConsoleHost is 0 for a program without a console.</summary>
internal readonly record struct Markers(bool ConsoleProgram, int ConsoleHost, string ClaudeSession, string ClaudeHost, bool Codex, bool Copilot, string Folder);

/// <summary>
/// Reads a process's console host, working folder and the few environment variables agents set for their children. An
/// environment holds secrets: only the variables named here leave this class, and the buffer is cleared after each read.
/// </summary>
internal sealed unsafe partial class MarkerReader
{
    private const int MaxChars = 256 << 10;
    private char[]? _buffer;

    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReadProcessMemory(nint process, nint address, void* buffer, nuint size, out nuint read);

    public Markers Read(int pid, bool folderOnly = false)
    {
        const uint queryLimited = 0x1000, readMemory = 0x0010;
        const int basicInformation = 0, imageInformation = 37, consoleHostProcess = 49;
        var handle = Native.OpenProcess(queryLimited | readMemory, false, pid);
        if (handle == 0) return new(false, 0, "", "", false, false, ""); // elevated or another user's
        try
        {
            // SECTION_IMAGE_INFORMATION holds the executable's subsystem at offset 32; 3 is a console program. For any
            // other program the console host value is meaningless.
            var image = stackalloc uint[16];
            var console = Native.NtQueryInformationProcess(handle, imageInformation, image, 16 * sizeof(uint), out _) == 0 && image[8] == 3;
            nint host = 0;
            if (!console || Native.NtQueryInformationProcess(handle, consoleHostProcess, &host, (uint)sizeof(nint), out _) != 0) host = 0;
            var result = new Markers(console, (int)(host & ~3), "", "", false, false, ""); // the low bits are flags
            // x64 layouts: PEB.ProcessParameters, then CurrentDirectory, Environment and EnvironmentSize within it.
            var basic = stackalloc nint[6];
            if (Native.NtQueryInformationProcess(handle, basicInformation, basic, (uint)(6 * sizeof(nint)), out _) != 0
                || !Value(basic[1] + 0x20, out nint parameters)) return result;
            if (Value(parameters + 0x38, out Native.UnicodeString folder) && folder.Length is > 0 and < 2048)
            {
                var text = new char[folder.Length / 2];
                fixed (char* p = text)
                    if (ReadProcessMemory(handle, (nint)folder.Buffer, p, folder.Length, out _)) result = result with { Folder = new(text) };
            }
            if (folderOnly) return result;
            if (!Value(parameters + 0x80, out nint environment) || environment == 0 || !Value(parameters + 0x3F0, out nuint bytes)) return result;
            var chars = (int)Math.Min(bytes / 2, MaxChars);
            _buffer ??= new char[MaxChars];
            fixed (char* p = _buffer)
                if (!ReadProcessMemory(handle, environment, p, (nuint)chars * 2, out _)) return result;
            var rest = _buffer.AsSpan(0, chars);
            while (rest.Length > 0)
            {
                var end = rest.IndexOf('\0');
                var entry = end < 0 ? rest : rest[..end];
                if (Is(entry, "CLAUDE_CODE_SESSION_ID=", out var v)) result = result with { ClaudeSession = v };
                else if (Is(entry, "CLAUDE_CODE_HOST_SESSION_ID=", out v)) result = result with { ClaudeHost = v };
                else if (entry.StartsWith("CODEX_THREAD_ID=") || entry.StartsWith("CODEX_SHELL=")) result = result with { Codex = true };
                else if (entry.StartsWith("COPILOT_AGENT_SESSION_ID=")) result = result with { Copilot = true };
                if (end < 0) break;
                rest = rest[(end + 1)..];
            }
            Array.Clear(_buffer, 0, chars);
            return result;
        }
        finally { Native.CloseHandle(handle); }

        bool Value<T>(nint address, out T value) where T : unmanaged
        {
            T v = default;
            var ok = ReadProcessMemory(handle, address, &v, (nuint)sizeof(T), out _);
            value = v;
            return ok;
        }
        static bool Is(ReadOnlySpan<char> entry, string key, out string value)
        {
            var match = entry.StartsWith(key);
            value = match ? new(entry[key.Length..]) : "";
            return match;
        }
    }

    public static string ImagePath(int pid)
    {
        var handle = Native.OpenProcess(0x1000, false, pid);
        if (handle == 0) return "";
        try
        {
            var path = stackalloc char[1024];
            uint length = 1024;
            return Native.QueryFullProcessImageNameW(handle, 0, path, ref length) ? new(path, 0, (int)length) : "";
        }
        finally { Native.CloseHandle(handle); }
    }
}
