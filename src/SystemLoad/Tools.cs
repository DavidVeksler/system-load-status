using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace SystemLoad;

/// <summary>An installed app, settings page or local site that shows a section in more detail.</summary>
public sealed record Tool(string Label, string Target, string Arguments = "", string? RequiredPath = null)
{
    public string Path => Environment.ExpandEnvironmentVariables(Target);
    public bool IsInstalled => RequiredPath is { } required ? System.IO.Path.Exists(Environment.ExpandEnvironmentVariables(required))
        : !System.IO.Path.IsPathRooted(Path) || File.Exists(Path);

    /// <summary>Starts the tool. Returns an error message, or null when it started or the user declined elevation.</summary>
    public string? Launch()
    {
        const int cancelledByUser = 1223;
        try
        {
            Process.Start(new ProcessStartInfo(Path, Arguments) { UseShellExecute = true })?.Dispose();
            return null;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == cancelledByUser) { return null; }
        catch (Exception e) when (e is Win32Exception or FileNotFoundException) { return $"{Label} did not start: {e.Message}"; }
    }
}

/// <summary>The tools on this PC, by section. Any that are missing are left out of the menus.</summary>
public static class Tools
{
    private static readonly SortedSet<string> MissingLabels = []; // first, because the lists below fill it
    private const string Sys = @"%SystemRoot%\System32\";
    private static readonly Tool
        TaskManager = new("Task Manager", Sys + "Taskmgr.exe"),
        ResourceMonitor = new("Resource Monitor", Sys + "resmon.exe"),
        Afterburner = new("MSI Afterburner", @"C:\Program Files (x86)\MSI Afterburner\MSIAfterburner.exe"),
        WizTree = new("WizTree", @"C:\Program Files\WizTree\WizTree64.exe");

    public static readonly Tool[] Cpu = Installed(
        TaskManager, ResourceMonitor,
        new("Ryzen Master", @"C:\Program Files\AMD\RyzenMaster\bin\AMD Ryzen Master.exe"),
        new("NZXT CAM", @"C:\Program Files\NZXT CAM\NZXT CAM.exe"),
        new("Performance Monitor", Sys + "perfmon.exe"));

    public static readonly Tool[] Radeon = Installed(
        new("AMD Software", @"C:\Program Files\AMD\CNext\CNext\RadeonSoftware.exe"), Afterburner,
        new("LM Studio", @"%LOCALAPPDATA%\Programs\LM Studio\LM Studio.exe"),
        new("Lemonade Server", @"%LOCALAPPDATA%\lemonade_server\bin\LemonadeServer.exe"));

    public static readonly Tool[] GeForce = Installed(
        new("NVIDIA App", @"C:\Program Files\NVIDIA Corporation\NVIDIA App\CEF\NVIDIA App.exe"),
        new("NVIDIA Control Panel", "explorer.exe",
            @"shell:AppsFolder\NVIDIACorp.NVIDIAControlPanel_56jybvy8sckqj!NVIDIACorp.NVIDIAControlPanel",
            @"%LOCALAPPDATA%\Packages\NVIDIACorp.NVIDIAControlPanel_56jybvy8sckqj"),
        Afterburner,
        new("nvidia-smi, live", Sys + "cmd.exe", "/k nvidia-smi --loop=2", Sys + "nvidia-smi.exe"));

    public static readonly Tool[] Memory = Installed(
        ResourceMonitor, TaskManager,
        new("Docker Desktop", @"C:\Program Files\Docker\Docker\Docker Desktop.exe"),
        new("Page file settings", Sys + "SystemPropertiesPerformance.exe"));

    public static readonly Tool[] Storage = Installed(
        WizTree, new("Samsung Magician", @"C:\Program Files (x86)\Samsung\Samsung Magician\SamsungMagician.exe"),
        new("dupeGuru", @"%LOCALAPPDATA%\Programs\Hardcoded Software\dupeGuru\dupeguru-win64.exe"),
        new("Disk Cleanup", Sys + "cleanmgr.exe"), new("Storage settings", "ms-settings:storagesense"));

    public static readonly Tool[] Network = Installed(
        ResourceMonitor, new("UniFi controller", "https://localhost:18443"),
        new("Network settings", "ms-settings:network-status"), new("Adapters", Sys + "control.exe", "ncpa.cpl"));

    public static readonly Tool[] Processes = Installed(TaskManager, ResourceMonitor);

    public static Tool[] ForDrive(string letter) => Installed(
        WizTree with { Label = $"Scan {letter} with WizTree", Arguments = $"\"{letter}\"" },
        new($"Open {letter} in Explorer", "explorer.exe", letter + "\\"),
        new($"Disk Cleanup on {letter}", Sys + "cleanmgr.exe", "/d " + letter[..1]));

    public static unsafe Tool[] ForProcess(int pid, string name)
    {
        const uint queryLimited = 0x1000;
        var handle = Sensors.Native.OpenProcess(queryLimited, false, pid);
        if (handle == 0) return Processes;
        var buffer = stackalloc char[1024];
        uint length = 1024;
        var found = Sensors.Native.QueryFullProcessImageNameW(handle, 0, buffer, ref length);
        Sensors.Native.CloseHandle(handle);
        var path = found ? new string(buffer, 0, (int)length) : "";
        return File.Exists(path)
            ? [new($"Show {name} in Explorer", "explorer.exe", $"/select,\"{path}\""), .. Processes] : Processes;
    }

    /// <summary>Configured tools that were not found on disk, for --dump.</summary>
    public static IReadOnlyCollection<string> Missing => MissingLabels;

    private static Tool[] Installed(params Tool[] tools)
    {
        foreach (var t in tools) if (!t.IsInstalled) MissingLabels.Add(t.Label);
        return Array.FindAll(tools, t => t.IsInstalled);
    }
}
