using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MiniDock;

/// <summary>系統監測的內容。打開時每秒更新，關閉後停止讀取。</summary>
class MonitorPanel : StackPanel
{
    static readonly Brush Blue = new SolidColorBrush(Color.FromRgb(10, 132, 255)), Grey = new SolidColorBrush(Color.FromArgb(70, 128, 128, 128));

    readonly Brush text, card;
    readonly Action close;
    Details? details;
    bool reading;

    public MonitorPanel(bool dark, Action close)
    {
        (this.close, Width, Margin) = (close, 312, new(5, 0, 5, 5));
        text = dark ? Brushes.White : new SolidColorBrush(Color.FromRgb(25, 25, 28));
        card = new SolidColorBrush(dark ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0));
        Show();
        Refresh();
    }

    public async void Refresh()
    {
        if (reading) return;
        reading = true;
        try { details = await Task.Run(SystemMonitor.Read); }
        catch { } // 個別項目讀取失敗，下一秒再試
        reading = false;
        Show();
    }

    void Show()
    {
        Children.Clear();
        var load = Card();
        load.Add(Meter("CPU", $"{SystemMonitor.Cpu}%", SystemMonitor.Cpu, 90));
        load.Add(Meter("記憶體", $"{Size(SystemMonitor.MemoryUsed)} / {Size(SystemMonitor.MemoryTotal)}　{SystemMonitor.Memory}%", SystemMonitor.Memory, 90));
        if (details is not { } d) { load.Add(Line("讀取中⋯", "")); return; }
        if (d.Gpu is { } gpu) load.Add(Meter("GPU", $"{gpu:0}%" + (d.GpuTemperature is { } t ? $"　{t:0}°C" : ""), gpu, 101));
        else if (d.GpuTemperature is { } only) load.Add(Line("GPU 溫度", $"{only:0}°C"));

        var storage = Card();
        foreach (var (name, free, total) in d.Drives) storage.Add(Meter(name, $"剩餘 {Size(free)} / {Size(total)}", 100.0 * (total - free) / Math.Max(1, total), 90));
        foreach (var disk in d.Disks)
        {
            var state = new[] { disk.Health switch { 0 => "良好", 1 => "警告", 2 => "故障", _ => "未知" }, disk.Temperature is { } c ? $"{c}°C" : "", disk.Life is { } life ? $"壽命 {life}%" : "" };
            storage.Add(Line(disk.Name, string.Join("　", state.Where(s => s != "")), disk.Health is 1 or 2));
        }

        var net = Card();
        net.Add(Line("網路", $"↓ {Size((long)d.Down)}/s　↑ {Size((long)d.Up)}/s"));
        var test = Line(SpeedTest.Status == "" ? "網路測速" : SpeedTest.Status, SpeedTest.Running ? "" : SpeedTest.Status == "" ? "開始" : "再測");
        ((TextBlock)test.Children[0]).Foreground = Blue;
        if (!SpeedTest.Running) ControlCenter.Press(test, () => { _ = SpeedTest.Run(); Show(); });
        net.Add(test);

        var top = Card();
        foreach (var (name, cpu, memory) in d.Top) top.Add(Line(name, $"{cpu:0.0}%　{Size(memory)}"));
        var open = Line("打開工作管理員", "");
        open.Opacity = 0.7;
        top.Add(ControlCenter.Press(open, () => { close(); Shell.Launch("taskmgr.exe"); }));
    }

    UIElementCollection Card()
    {
        var content = new StackPanel();
        Children.Add(new Border { Child = content, Background = card, CornerRadius = new(14), Padding = new(12, 6, 12, 8), Margin = new(0, 5, 0, 3) });
        return content.Children;
    }

    DockPanel Line(string name, string value, bool alarm = false)
    {
        var right = new TextBlock { Text = value, Foreground = alarm ? Brushes.OrangeRed : text, FontSize = 12 };
        DockPanel.SetDock(right, System.Windows.Controls.Dock.Right);
        return new()
        {
            Background = Brushes.Transparent, Margin = new(0, 3, 0, 2),
            Children = { right, new TextBlock { Text = name, Foreground = text, FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(0, 0, 8, 0) } },
        };
    }

    StackPanel Meter(string name, string value, double percent, double limit) => new()
    {
        Children =
        {
            Line(name, value),
            new Border
            {
                Height = 5, CornerRadius = new(2.5), Background = Grey, Margin = new(0, 1, 0, 3),
                Child = new Border { Width = 288 * Math.Clamp(percent, 1, 100) / 100, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new(2.5), Background = percent >= limit ? Brushes.OrangeRed : Blue },
            },
        },
    };

    static string Size(long bytes) => bytes switch
    {
        >= 1L << 40 => $"{bytes / (double)(1L << 40):0.0} TB", >= 10L << 30 => $"{bytes >> 30} GB", >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB", _ => $"{bytes >> 10} KB",
    };
}
