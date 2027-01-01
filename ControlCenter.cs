using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Windows.Devices.Radios;

namespace MiniDock;

/// <summary>控制中心的內容：網路、藍牙、深色模式、音量、亮度、正在播放。每次打開時建立，關閉後釋放。</summary>
class ControlCenter : StackPanel
{
    const string WifiIcon = "M2,7 A8.5,8.5 0 0 1 14,7 M4.5,9.7 A5,5 0 0 1 11.5,9.7 M8,12.6 H8.01", WiredIcon = "M4.5,4.5 L1,8 L4.5,11.5 M11.5,4.5 L15,8 L11.5,11.5 M5.6,8 H5.61 M8,8 H8.01 M10.4,8 H10.41",
        BluetoothIcon = "M4.5,5 L11.5,11 L8,14 V2 L11.5,5 L4.5,11", MoonIcon = "M13,9.5 A5.5,5.5 0 1 1 6.5,3 A4.5,4.5 0 0 0 13,9.5 Z", CropIcon = "M4,1.5 V12 H14.5 M1.5,4 H12 V14.5", ScreenIcon = "M2,3 H14 V11 H2 Z M5.5,14 H10.5",
        SpeakerIcon = "M1.5,6 H4 L7.5,3 V13 L4,10 H1.5 Z M10.5,6 A3,3 0 0 1 10.5,10", SunIcon = "M8,5 A3,3 0 1 1 7.99,5 M8,1.5 V2.5 M8,13.5 V14.5 M1.5,8 H2.5 M13.5,8 H14.5 M3.4,3.4 L4.1,4.1 M11.9,11.9 L12.6,12.6 M12.6,3.4 L11.9,4.1 M4.1,11.9 L3.4,12.6",
        PlayIcon = "M5,3 L13,8 L5,13 Z", PauseIcon = "M5.5,3.5 V12.5 M10.5,3.5 V12.5", NextIcon = "M3.5,4 L9.5,8 L3.5,12 Z M12.5,4 V12", PreviousIcon = "M12.5,4 L6.5,8 L12.5,12 Z M3.5,4 V12";
    static readonly Brush Blue = new SolidColorBrush(Color.FromRgb(10, 132, 255)), Grey = new SolidColorBrush(Color.FromArgb(70, 128, 128, 128));

    readonly Brush text, card;
    readonly Action close;
    readonly Border network, bluetooth;
    readonly Border music = new();
    readonly bool wired;
    Radio? wifiRadio, bluetoothRadio;
    string played = "-";

    public ControlCenter(bool dark, bool wired, Action close)
    {
        (this.close, this.wired, Width) = (close, wired, 312);
        text = dark ? Brushes.White : new SolidColorBrush(Color.FromRgb(25, 25, 28));
        card = new SolidColorBrush(dark ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0));
        Margin = new(5);

        var top = new Grid { Height = 104 };
        for (int i = 0; i < 4; i++) top.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        top.RowDefinitions.Add(new());
        top.RowDefinitions.Add(new());
        void Put(UIElement item, int column, int row, int columns, int rows)
        {
            Grid.SetColumn(item, column); Grid.SetRow(item, row); Grid.SetColumnSpan(item, columns); Grid.SetRowSpan(item, rows);
            top.Children.Add(item);
        }
        network = new();
        bluetooth = new() { Margin = new(0, 8, 0, 0) };
        Put(Card(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { network, bluetooth } }, new(0, 0, 4, 0)), 0, 0, 2, 2);
        Put(Card(Toggle(MoonIcon, dark, "深色模式", dark ? "開啟" : "關閉", () => { close(); Shell.DarkMode = !dark; }, null), new(4, 0, 0, 4)), 2, 0, 2, 1);
        Put(Small(CropIcon, "截圖", () => Shell.Launch("ms-screenclip:"), new(4, 4, 4, 0)), 2, 1, 1, 1);
        Put(Small(ScreenIcon, "投影", () => Shell.WinKey('P'), new(4, 4, 0, 0)), 3, 1, 1, 1);
        Children.Add(top);

        Children.Add(Level("音量", SpeakerIcon, Audio.Muted ? 0 : Audio.Volume ?? 0, v => { Audio.Volume = (float)v; Audio.Muted = false; }));
        int place = Children.Count;
        Children.Add(music);
        Children.Add(Press(new TextBlock { Text = "Windows 快速設定", Foreground = text, Opacity = 0.7, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 10, 0, 2) }, () => { close(); Shell.WinKey('A'); }));

        Player.Update();
        Refresh();
        ShowRadios();
        FindRadios();
        Media.Background(() => // 螢幕回應較慢，不要卡住畫面
        {
            if (Brightness.Read() is { } value)
                Dispatcher.BeginInvoke(() => Children.Insert(place, Level("亮度", SunIcon, value / 100.0, v => Brightness.Set((int)Math.Round(v * 100)))));
        });
    }

    /// <summary>正在播放的內容；沒有音樂時不顯示。</summary>
    public void Refresh()
    {
        Player.Update();
        var key = $"{Player.Title}|{Player.Playing}|{Player.Cover != null}";
        if (key == played) return;
        played = key;
        if (Player.Title == "") { music.Child = null; return; }
        var row = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { Key(PreviousIcon, -1), Key(Player.Playing ? PauseIcon : PlayIcon, 0), Key(NextIcon, 1) } };
        DockPanel.SetDock(buttons, System.Windows.Controls.Dock.Right);
        row.Children.Add(buttons);
        row.Children.Add(new Border { Width = 40, Height = 40, CornerRadius = new(7), Background = Look.Square(Player.Cover) is { } cover ? new ImageBrush(cover) : Grey });
        row.Children.Add(new TextBlock { Text = Player.Title, Foreground = text, FontSize = 12, Margin = new(10, 0, 4, 0), TextWrapping = TextWrapping.Wrap, MaxHeight = 34, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        music.Child = Card(row, new(0, 8, 0, 0));
    }

    async void FindRadios()
    {
        try
        {
            if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed) return; // 不允許切換時，仍可點進 Windows 設定
            var radios = await Radio.GetRadiosAsync();
            (wifiRadio, bluetoothRadio) = (radios.FirstOrDefault(r => r.Kind == RadioKind.WiFi), radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth));
            ShowRadios();
        }
        catch { } // 系統不支援
    }

    void ShowRadios()
    {
        bool wifi = wifiRadio?.State == RadioState.On;
        var joined = Wireless.Networks(false).Networks.FirstOrDefault(n => n.Connected)?.Name;
        network.Child = wired && !wifi && joined == null
            ? Toggle(WiredIcon, true, "有線網路", "已連線", () => Open("ms-settings:network"), () => Open("ms-settings:network"))
            : Toggle(WifiIcon, wifi || joined != null, "Wi‑Fi", joined ?? (wifi ? "未連線" : "關閉"), () => Switch(wifiRadio, "ms-settings:network-wifi"), () => Open("ms-availablenetworks:"));
        bool on = bluetoothRadio is { } radio ? radio.State == RadioState.On : Wireless.BluetoothOn();
        int connected = on ? Wireless.BluetoothDevices().Count(d => d.Connected) : 0;
        bluetooth.Child = Toggle(BluetoothIcon, on, "藍牙", !on ? "關閉" : connected > 0 ? $"{connected} 個裝置" : "開啟", () => Switch(bluetoothRadio, "ms-settings:bluetooth"), () => Open("ms-settings:bluetooth"));
    }

    async void Switch(Radio? radio, string settings)
    {
        if (radio == null) { Open(settings); return; }
        try { await radio.SetStateAsync(radio.State == RadioState.On ? RadioState.Off : RadioState.On); }
        catch { Open(settings); return; }
        ShowRadios();
    }

    void Open(string target) { close(); Shell.Launch(target); }

    // ───── 元件 ─────

    static Path Icon(string data, Brush brush, double size = 16) => new()
    {
        Data = Geometry.Parse(data), Stroke = brush, StrokeThickness = 1.5, Width = 16, Height = 16, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        LayoutTransform = new ScaleTransform(size / 16, size / 16), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    Border Card(UIElement child, Thickness margin) => new() { Child = child, Background = card, CornerRadius = new(14), Padding = new(10, 7, 10, 7), Margin = margin };

    static T Press<T>(T item, Action action) where T : FrameworkElement
    {
        item.Cursor = Cursors.Hand;
        item.MouseLeftButtonDown += (_, e) => e.Handled = true;
        item.MouseLeftButtonUp += (_, e) => { e.Handled = true; action(); };
        return item;
    }

    /// <summary>圓形開關加上名稱與狀態。點圖示切換，點文字看詳細（沒有詳細就一起切換）。</summary>
    StackPanel Toggle(string icon, bool on, string name, string state, Action toggle, Action? details) => new()
    {
        Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
        Children =
        {
            Press(new Border { Width = 30, Height = 30, CornerRadius = new(15), Background = on ? Blue : Grey, Child = Icon(icon, on ? Brushes.White : text) }, toggle),
            Press(new StackPanel
            {
                Margin = new(9, 0, 0, 0), Width = 86, Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center,
                Children = { new TextBlock { Text = name, Foreground = text, FontSize = 12.5, FontWeight = FontWeights.SemiBold }, new TextBlock { Text = state, Foreground = text, FontSize = 11, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis } },
            }, details ?? toggle),
        },
    };

    Border Small(string icon, string name, Action action, Thickness margin)
    {
        var tile = Card(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Icon(icon, text), new TextBlock { Text = name, Foreground = text, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 2, 0, 0) } } }, margin);
        tile.Padding = new(2);
        return Press(tile, () => { close(); action(); });
    }

    Border Level(string name, string icon, double value, Action<double> changed)
    {
        var slider = new Slider { Maximum = 1, Value = value, IsMoveToPointEnabled = true };
        slider.ValueChanged += (_, e) => changed(e.NewValue);
        var image = Icon(icon, text);
        image.Margin = new(0, 0, 9, 0);
        var row = new DockPanel { Margin = new(0, 5, 0, 1), Children = { image, slider } };
        return Card(new StackPanel { Children = { new TextBlock { Text = name, Foreground = text, FontSize = 12.5, FontWeight = FontWeights.SemiBold }, row } }, new(0, 8, 0, 0));
    }

    Border Key(string icon, int step) => Press(new Border { Width = 28, Height = 40, Background = Brushes.Transparent, Child = Icon(icon, text, step == 0 ? 19 : 15) }, () => { Player.Command(step); Refresh(); });
}

/// <summary>螢幕亮度 0–100：筆電螢幕走 WMI，外接螢幕走 DDC/CI。兩者都不支援時為 null。</summary>
static class Brightness
{
    static int pending = -1;

    public static int? Read() => Wmi(null) ?? Ddc(null);

    /// <summary>拖動時只送出最新的值，不會排隊。</summary>
    public static void Set(int value)
    {
        if (Interlocked.Exchange(ref pending, value) >= 0) return;
        Media.Background(() =>
        {
            int v;
            do { v = Volatile.Read(ref pending); _ = Wmi(v) ?? Ddc(v); } while (Interlocked.CompareExchange(ref pending, -1, v) != v);
        });
    }

    static int? Wmi(int? value)
    {
        static object? Call(object target, string name, BindingFlags kind, params object[] args) => target.GetType().InvokeMember(name, kind, null, target, args);
        try
        {
            var wmi = Marshal.BindToMoniker(@"winmgmts:root\wmi");
            var found = (System.Collections.IEnumerable)Call(wmi, "ExecQuery", BindingFlags.InvokeMethod, "SELECT * FROM " + (value == null ? "WmiMonitorBrightness" : "WmiMonitorBrightnessMethods") + " WHERE Active=TRUE")!;
            foreach (var monitor in found)
            {
                if (value is { } v) Call(monitor, "WmiSetBrightness", BindingFlags.InvokeMethod, 0, v);
                return value ?? Convert.ToInt32(Call(monitor, "CurrentBrightness", BindingFlags.GetProperty));
            }
        }
        catch { } // 桌上型電腦沒有這個功能
        return null;
    }

    static int? Ddc(int? value)
    {
        var monitors = new Monitor[1];
        try
        {
            nint screen = MonitorFromPoint(0, 1);
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(screen, out int count) || count < 1) return null;
            monitors = new Monitor[count];
            if (!GetPhysicalMonitorsFromHMONITOR(screen, count, monitors)) return null;
            try
            {
                if (!GetMonitorBrightness(monitors[0].Handle, out int low, out int now, out int high) || high <= low) return null;
                if (value is { } v) SetMonitorBrightness(monitors[0].Handle, low + (high - low) * v / 100);
                return value ?? (now - low) * 100 / (high - low);
            }
            finally { DestroyPhysicalMonitors(count, monitors); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    struct Monitor { public nint Handle; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Name; }

    [DllImport("user32")] static extern nint MonitorFromPoint(long point, int flags);
    [DllImport("dxva2")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint screen, out int count);
    [DllImport("dxva2")] static extern bool GetPhysicalMonitorsFromHMONITOR(nint screen, int count, [Out] Monitor[] monitors);
    [DllImport("dxva2")] static extern bool DestroyPhysicalMonitors(int count, Monitor[] monitors);
    [DllImport("dxva2")] static extern bool GetMonitorBrightness(nint monitor, out int low, out int now, out int high);
    [DllImport("dxva2")] static extern bool SetMonitorBrightness(nint monitor, int value);
}
