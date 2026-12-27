using System.IO;
using System.Text.Json;
using System.Windows;
using SystemLoad.Sensors;

namespace SystemLoad;

public partial class App : Application
{
    private void OnStartup(object sender, StartupEventArgs e)
    {
        // Diagnostics: --dump <file.json> writes one reading and exits.
        if (e.Args is ["--dump", var dump])
        {
            using var sampler = new Sampler();
            Thread.Sleep(1000);
            sampler.Sample(); // warm up, so timings exclude JIT
            Thread.Sleep(1000);
            var snapshot = sampler.Sample();
            var raw = (sampler.Vendor(0) as Adl)?.Raw().ToDictionary(x => x.Id, x => x.Value);
            var homeNetwork = Task.Run(HomeNetworkMonitor.ReadOnce).GetAwaiter().GetResult();
            File.WriteAllText(dump, JsonSerializer.Serialize(new { snapshot, homeNetwork, radeonRaw = raw, timingsMs = sampler.Timings, missingTools = Tools.Missing },
                new JsonSerializerOptions { WriteIndented = true }));
            Shutdown();
            return;
        }
        // --screenshot <file.png> [seconds] [tab header] renders the window to a file after collecting some history.
        if (e.Args is ["--screenshot", ..]) // WPF renders blank in a disconnected remote session without this
            AppContext.SetSwitch("Switch.System.Windows.Media.ShouldRenderEvenWhenNoDisplayDevicesAreAvailable", true);
        var window = new MainWindow();
        if (e.Args is ["--screenshot", var png, ..])
            window.CaptureThenExit(png, e.Args.Length > 2 ? int.Parse(e.Args[2]) : 8, e.Args.ElementAtOrDefault(3));
        window.Show();
    }
}
