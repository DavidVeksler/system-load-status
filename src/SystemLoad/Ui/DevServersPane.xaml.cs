using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SystemLoad.Sensors;

namespace SystemLoad.Ui;

public partial class DevServersPane : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DevServers _sensor = new();
    private List<DevServer> _rows = [];
    private bool _all, _busy;
    public TableSort Sort { get; }

    public DevServersPane()
    {
        Sort = new(() => { ShowRows(); Scroller.ScrollToTop(); });
        InitializeComponent();
        Loaded += Refresh;
        _timer.Tick += Refresh;
        Unloaded += (_, _) => _timer.Stop();
    }

    private async void Refresh(object? sender, EventArgs e)
    {
        if (_busy || DataContext is not MainViewModel model) return;
        _busy = true;
        try
        {
            var processes = model.CurrentProcesses;
            _rows = await Task.Run(() => _sensor.Read(processes));
            ShowRows();
        }
        catch (Win32Exception ex) { Summary.Text = ex.Message; }
        finally
        {
            _busy = false;
            if (IsLoaded) _timer.Start();
        }
    }

    private void Toggle(object sender, RoutedEventArgs e)
    {
        _all = !_all;
        Filter.Text = _all ? "Show dev servers" : "Show all listeners";
        ShowRows();
        Scroller.ScrollToTop();
    }

    private void ShowRows()
    {
        var rows = _rows.Where(r => _all || r.Developer).OrderBy(r => r.Port).ToList();
        Summary.Text = $"{rows.Count} {(_all ? "TCP listeners" : "likely dev listeners")}     ·     {_rows.Count} total     ·     Updated every 5 seconds";
        Lines.ItemsSource = Sort.Key switch
        {
            "Port" => Sort.Order(rows, r => r.Port),
            "Name" => Sort.Order(rows, r => r.Name),
            "Pid" => Sort.Order(rows, r => r.Pid),
            "Project" => Sort.Order(rows, r => r.Project),
            "Uptime" => Sort.Order(rows, r => r.Uptime),
            "Address" => Sort.Order(rows, r => r.Address),
            "Url" => Sort.Order(rows, r => r.Url),
            _ => rows
        };
    }

    private void Open(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is DevServer { Url: { } url } && new Tool("Browser", url).Launch() is { } error)
            Summary.Text = error;
    }
}
