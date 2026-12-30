using System.Net;
using System.Runtime.InteropServices;

namespace SystemLoad.Sensors;

internal record DevServer(int Port, string Address, string Name, int Pid, string Folder,
    TimeSpan? Uptime, string? Url, bool Developer)
{
    public string Age => Uptime is { } t ? (t.Days > 0 ? $"{t.Days}d " : "") + t.ToString(@"hh\:mm\:ss") : "—";
    public string Project => Folder.TrimEnd('\\').Split('\\').LastOrDefault() ?? "";
}

internal sealed partial class DevServers
{
    private readonly MarkerReader _reader = new();
    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "node", "bun", "deno", "dotnet", "iisexpress", "python", "pythonw", "uv", "java", "javaw",
        "ruby", "php", "go", "nginx", "httpd", "caddy", "com.docker.backend", "wslrelay"
    };

    public List<DevServer> Read(ProcReading[] processes)
    {
        var rows = new List<DevServer>();
        var owners = processes.ToDictionary(p => p.Pid);
        var folders = new Dictionary<int, string>();
        foreach (var (ip, port, pid) in Listeners(false).Concat(Listeners(true)))
        {
            owners.TryGetValue(pid, out var owner);
            if (!folders.TryGetValue(pid, out var folder))
                folders[pid] = folder = _reader.Read(pid, folderOnly: true).Folder;
            var name = owner?.Name ?? "—";
            var developer = Hosts.Contains(name) || folder.StartsWith(Worktrees.Root + "\\", StringComparison.OrdinalIgnoreCase)
                || port is 3000 or 3001 or 4200 or 5000 or 5001 or 5173 or 5174 or 8000 or 8080 or 8443;
            var local = ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Loopback)
                || ip.Equals(IPAddress.IPv6Loopback);
            var scheme = port is 443 or 44300 or 5001 or 8443 ? "https" : "http";
            rows.Add(new(port, ip.ToString(), name, pid, folder,
                owner is { Created: > 0 } ? DateTime.UtcNow - DateTime.FromFileTimeUtc(owner.Created) : null,
                local ? $"{scheme}://localhost:{port}" : null, developer));
        }
        return rows;
    }

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetExtendedTcpTable(byte[]? table, ref int size, int order, int family, int kind, int reserved);

    // TCP_TABLE_OWNER_PID_LISTENER. IPv6 adds a scope ID after each address.
    private static List<(IPAddress, int, int)> Listeners(bool ipv6)
    {
        int size = 0;
        byte[]? data = null;
        while (true)
        {
            var result = GetExtendedTcpTable(data, ref size, 0, ipv6 ? 23 : 2, 3, 0);
            if (result == 0 && data != null) break;
            if (result != 122) throw new System.ComponentModel.Win32Exception((int)result);
            data = new byte[size];
        }
        List<(IPAddress, int, int)> rows = [];
        int count = BitConverter.ToInt32(data);
        for (int i = 0; i < count; i++)
        {
            var row = data.AsSpan(4 + i * (ipv6 ? 56 : 24));
            var ip = ipv6 ? new IPAddress(row[..16], BitConverter.ToUInt32(row[16..])) : new IPAddress(row[4..8]);
            var port = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(row[(ipv6 ? 20 : 8)..]);
            rows.Add((ip, port, BitConverter.ToInt32(row[(ipv6 ? 52 : 20)..])));
        }
        return rows;
    }
}
