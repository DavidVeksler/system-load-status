using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SystemLoad.Sensors;
using SystemLoad.Ui;

namespace SystemLoad;

public partial class MainWindow : Window
{
    private readonly MainViewModel _model = new();
    private readonly CancellationTokenSource _stop = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _model;
        Icon = DrawIcon();
        Panes.SelectionChanged += (_, e) =>
        {
            if (e.OriginalSource == Panes) _model.ShowProcesses(Panes.SelectedIndex == 0);
        };
        // Fit smaller desktops such as a remote session.
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 16);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 16);
        SourceInitialized += (_, _) =>
        {
            const int useDarkTitleBar = 20;
            Native.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, useDarkTitleBar, 1, sizeof(int));
        };
        Loaded += (_, _) => _ = Task.Run(SampleLoop);
        Closed += (_, _) => _stop.Cancel();
    }

    private async Task SampleLoop()
    {
        try
        {
            using var sampler = new Sampler();
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(_stop.Token))
            {
                try
                {
                    var snapshot = sampler.Sample();
                    await Dispatcher.InvokeAsync(() => _model.Update(snapshot));
                }
                catch (InvalidOperationException e) // one failed reading; the next tick tries again
                {
                    await Dispatcher.InvokeAsync(() => _model.Status = "Reading failed: " + e.Message);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            await Dispatcher.InvokeAsync(() => _model.Status = "Sensors stopped: " + e.Message);
        }
    }

    private void OnPin(object sender, RoutedEventArgs e) => Topmost = Pin.IsChecked == true;
    private void OnTools(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        ShowMenu(button, (Tool[])button.Tag);
    }

    private void OnDrive(object sender, RoutedEventArgs e) =>
        ShowMenu((UIElement)sender, Tools.ForDrive(((DriveRow)((FrameworkElement)sender).DataContext).Letter));

    private void OnProcess(object sender, RoutedEventArgs e)
    {
        // The row is reused for another process on the next sample, so read it now.
        var row = (ProcRow)((FrameworkElement)sender).DataContext;
        ShowMenu((UIElement)sender, Tools.ForProcess(row.Pid, row.Name), atPointer: true);
    }

    private void ShowMenu(UIElement owner, Tool[] tools, bool atPointer = false)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = owner,
            Placement = atPointer && owner.IsMouseOver ? PlacementMode.MousePoint : PlacementMode.Bottom,
        };
        foreach (var tool in tools)
        {
            var item = new MenuItem { Header = tool.Label };
            item.Click += (_, _) => _model.Notice = tool.Launch() ?? "";
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    public async void CaptureThenExit(string path, int seconds, string? tab = null)
    {
        if (tab is not null) Panes.SelectedItem = Panes.Items.OfType<TabItem>().First(t => tab.Equals(t.Header));
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        var root = (FrameworkElement)Content;
        var size = new Size(root.ActualWidth + root.Margin.Left + root.Margin.Right, root.ActualHeight + root.Margin.Top + root.Margin.Bottom);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Background, null, new(size));
            dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None }, null,
                new(root.Margin.Left, root.Margin.Top, root.ActualWidth, root.ActualHeight));
        }
        var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        using (var file = File.Create(path)) encoder.Save(file);
        Close();
    }

    /// <summary>Three bars in the CPU, Radeon and GeForce colours.</summary>
    private static RenderTargetBitmap DrawIcon()
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRoundedRectangle(Palette.Surface, null, new(0, 0, 64, 64), 12, 12);
            dc.DrawRoundedRectangle(Palette.Cpu, null, new(11, 14, 11, 38), 3, 3);
            dc.DrawRoundedRectangle(Palette.Radeon, null, new(27, 26, 11, 26), 3, 3);
            dc.DrawRoundedRectangle(Palette.GeForce, null, new(43, 34, 11, 18), 3, 3);
        }
        var bitmap = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }
}
