using System.Globalization;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace MiniDock;

/// <summary>頂部選單列。由 DockWindow 的計時器驅動；以 AppBar 保留空間，最大化視窗會排在它下方。</summary>
class MenuBar : Window
{
    const double BarHeight = 28;

    readonly DockWindow dock;
    readonly DockPanel panel = new();
    readonly TextBlock appName = new() { FontWeight = FontWeights.Bold, MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock clock = new();
    readonly MenuItem battery, network, input, volume, bluetooth, weather, control, monitor;
    readonly (string Name, MenuItem Item)[] optional;
    readonly Settings settings;
    ControlCenter? center;
    MonitorPanel? details;
    Brush badgeText = Brushes.White;
    string badge = "";
    bool? native;
    readonly Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);
    nint handle, target;                // target：目前操作中的視窗，0 = 桌面
    string targetId = "";
    Shell.AppBar space = null!;
    double dpi = 1;
    string volumeKey = "", weatherKey = "-";
    int tick, nextDiskCheck;

    public MenuBar(DockWindow dock, Settings settings)
    {
        (this.dock, this.settings) = (dock, settings);
        Title = "MiniDock Menu Bar";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = ShowActivated = false;
        Topmost = true;
        Height = BarHeight;
        FontFamily = Look.Font;
        FontSize = 13;

        var left = new Menu { Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center, Padding = new(6, 0, 0, 0) };
        left.Items.Add(Header(Glyph("M3.5,2.5 H12.5 A1.5,1.5 0 0 1 14,4 V12 A1.5,1.5 0 0 1 12.5,13.5 H3.5 A1.5,1.5 0 0 1 2,12 V4 A1.5,1.5 0 0 1 3.5,2.5 Z M5,10.5 H11"), SystemMenu));
        left.Items.Add(Header(appName, AppMenu));
        left.Items.Add(Header("視窗", WindowMenu));
        left.Items.Add(Header("前往", GoMenu));
        left.Items.Add(Header("桌面", DesktopMenu));

        var right = new Menu { Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center, Padding = new(0, 0, 6, 0), HorizontalAlignment = HorizontalAlignment.Right };
        MenuItem tray, search;
        right.Items.Add(tray = Button(Glyph("M10,4.5 L6.5,8 L10,11.5"), () => Shell.ToggleTrayPanel((int)((Left + Width - 8) * dpi), (int)((Top + Height + 6) * dpi))));
        right.Items.Add(monitor = Header("", MonitorMenu));
        right.Items.Add(weather = Header("", WeatherMenu));
        right.Items.Add(input = Header("", InputMenu));
        right.Items.Add(volume = Header("", VolumeMenu));
        volume.MouseWheel += (_, e) => { Audio.Volume += e.Delta > 0 ? 0.04f : -0.04f; UpdateVolume(); };
        right.Items.Add(bluetooth = Header("", BluetoothMenu));
        right.Items.Add(battery = Button(null, () => Shell.Launch("ms-settings:powersleep")));
        right.Items.Add(network = Header("", items => WifiMenu(items, true)));
        right.Items.Add(search = Button(Glyph("M11.2,7 A4.2,4.2 0 1 1 2.8,7 A4.2,4.2 0 1 1 11.2,7 M10.2,10.2 L13.5,13.5"), () => Shell.WinKey('S')));
        right.Items.Add(control = Header(Glyph("M5,2.5 H11 A2.2,2.2 0 0 1 11,6.9 H5 A2.2,2.2 0 0 1 5,2.5 Z M5,9.1 H11 A2.2,2.2 0 0 1 11,13.5 H5 A2.2,2.2 0 0 1 5,9.1 Z M5,4.7 H5.01 M11,11.3 H11.01"), ControlMenu));
        right.Items.Add(Button(clock, Shell.OpenCalendar));

        optional = [("隱藏的圖示", tray), ("系統監測", monitor), ("天氣", weather), ("輸入法", input), ("音量", volume), ("藍牙", bluetooth), ("電池", battery), ("網路", network), ("搜尋", search), ("控制中心", control)];
        foreach (var (name, item) in optional) System.Windows.Automation.AutomationProperties.SetName(item, name); // 螢幕報讀與自動測試用
        ShowItems();
        MouseRightButtonUp += (_, e) => { e.Handled = true; ChooseItems(); };

        DockPanel.SetDock(left, System.Windows.Controls.Dock.Left);
        panel.Children.Add(left);
        panel.Children.Add(right);
        Content = panel;

        SourceInitialized += (_, _) =>
        {
            handle = new WindowInteropHelper(this).Handle;
            Shell.MakeOverlay(handle);
            space = new(handle, 1);
        };
        control.SubmenuClosed += (_, _) => { center = null; control.Items.Clear(); control.Items.Add(new Separator()); };
        monitor.SubmenuClosed += (_, _) => { details = null; monitor.Items.Clear(); monitor.Items.Add(new Separator()); Task.Run(SystemMonitor.Stop); };
        Closed += (_, _) => space.Release();
    }

    // ───── 更新 ─────

    public void ApplyLook(BitmapSource? glass, bool dark, Rect screen)
    {
        panel.Resources = Menus.Theme(dark);
        Foreground = dark ? Brushes.White : new SolidColorBrush(Color.FromRgb(25, 25, 28));
        Background = Look.GlassBrush(glass, screen, new(screen.X, screen.Y, screen.Width, BarHeight));
        badgeText = dark ? new SolidColorBrush(Color.FromRgb(30, 34, 48)) : Brushes.White;
        badge = ""; // 顏色改變，重新產生
        panel.Background = new SolidColorBrush(dark ? Color.FromArgb(115, 20, 20, 26) : Color.FromArgb(125, 255, 255, 255));
    }

    public void Place(double dpi)
    {
        this.dpi = dpi;
        var r = space.Reserve(Math.Round(BarHeight * dpi));
        r.Scale(1 / dpi, 1 / dpi);
        Shell.Place(this, r, dpi);
    }

    public void Update(bool fullscreen)
    {
        Visibility = fullscreen ? Visibility.Hidden : Visibility.Visible;

        if (Shell.ActiveApp() is { } active && active != (target, targetId))
        {
            (target, targetId) = active;
            if (!names.TryGetValue(targetId, out var name)) names[targetId] = name = targetId == "" ? "桌面" : Shell.Name(targetId);
            appName.Text = name;
        }
        clock.Text = DateTime.Now.ToString("M月d日 ddd  HH:mm", CultureInfo.GetCultureInfo("zh-TW"));
        if (tick % 3 == 0)
        {
            (var text, native) = InputMethod.Current(target != 0 ? target : Shell.GetForegroundWindow());
            if (text != badge) input.Header = Badge(badge = text);
        }
        if (tick % 10 == 0) { UpdateVolume(); UpdateWeather(); center?.Refresh(); details?.Refresh(); }
        if (monitor.IsVisible && tick % (details == null ? 20 : 10) == 0) UpdateMonitor();
        if (tick++ % 50 == 0) UpdateStatus(); // 每 5 秒
    }

    /// <summary>平常每 2 秒一次；記憶體快滿或硬碟有警告時變成紅色。硬碟每小時檢查一次。</summary>
    void UpdateMonitor()
    {
        SystemMonitor.Update();
        if (tick >= nextDiskCheck) { nextDiskCheck = tick + 36000; Task.Run(SystemMonitor.CheckDisks); }
        monitor.Header = new TextBlock { Text = $"CPU {SystemMonitor.Cpu}%  RAM {SystemMonitor.Memory}%", FontSize = 12, MinWidth = 108, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        if (SystemMonitor.Memory >= 90 || SystemMonitor.DiskTrouble) ((TextBlock)monitor.Header).Foreground = Brushes.OrangeRed;
    }

    void MonitorMenu(ItemCollection items) => Panel(items, monitor, close => details = new(Shell.DarkMode, close));

    /// <summary>在選單裡放入整塊面板，不使用一般選單項目的樣式。</summary>
    static void Panel(ItemCollection items, MenuItem owner, Func<Action, UIElement> create)
    {
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.ContentSourceProperty, "Header");
        var panel = create(() => { owner.IsSubmenuOpen = false; System.Windows.Input.Mouse.Capture(null); });
        items.Add(new MenuItem { Header = panel, StaysOpenOnClick = true, Template = new(typeof(MenuItem)) { VisualTree = content } });
    }

    void ShowItems()
    {
        foreach (var (name, item) in optional) item.Visibility = settings.HiddenItems.Contains(name) ? Visibility.Collapsed : Visibility.Visible;
        tick = 0; // 立刻更新剛顯示的項目
    }

    /// <summary>選擇右側要顯示哪些項目。在選單列上按右鍵也會打開。</summary>
    public void ChooseItems()
    {
        var menu = new ContextMenu { Resources = panel.Resources, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, PlacementTarget = clock };
        foreach (var (name, _) in optional)
            menu.Items.Add(name, () =>
            {
                if (!settings.HiddenItems.Remove(name)) settings.HiddenItems.Add(name);
                settings.Save();
                ShowItems();
            }, !settings.HiddenItems.Contains(name));
        Shell.SetForegroundWindow(handle); // 否則點選單外面時不會關閉
        menu.IsOpen = true;
    }

    /// <summary>還沒設定城市時只顯示淡色圖示。</summary>
    void UpdateWeather()
    {
        var (code, day, known) = (Weather.Code, Weather.Day, Weather.Temperature != null);
        var key = known ? $"{code}{day}{Weather.Temperature:0}" : "";
        if (key == weatherKey) return;
        weatherKey = key;
        const string cloud = "A2.8,2.8 0 0 1 4.5,Y A3.8,3.8 0 0 1 11.7,Z A2.7,2.7 0 0 1 11.5,X Z";
        var icon = code > 50 ? "M4.5,10 " + cloud.Replace("X", "10").Replace("Y", "4.4").Replace("Z A", "4.6 A") + " M6,12 L5.3,14 M9,12 L8.3,14 M12,12 L11.3,14"
            : code > 1 ? "M4.5,12 " + cloud.Replace("X", "12").Replace("Y", "6.4").Replace("Z A", "6.6 A")
            : day ? "M8,5 A3,3 0 1 1 7.99,5 M8,1.5 V2.5 M8,13.5 V14.5 M1.5,8 H2.5 M13.5,8 H14.5 M3.4,3.4 L4.1,4.1 M11.9,11.9 L12.6,12.6 M12.6,3.4 L11.9,4.1 M4.1,11.9 L3.4,12.6"
            : "M13,9.5 A5.5,5.5 0 1 1 6.5,3 A4.5,4.5 0 0 0 13,9.5 Z";
        weather.Header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { Glyph(icon, known ? 1 : 0.5), new TextBlock { Text = known ? $"{Weather.Temperature:0}°" : "", Margin = new(known ? 5 : 0, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center } },
        };
    }

    void WeatherMenu(ItemCollection items)
    {
        if (Weather.Place != "")
        {
            items.Add(new MenuItem { Header = new DeskWidgets.Card(DeskWidgets.Weather, false) { Width = 340, Height = 170 }, StaysOpenOnClick = true });
            items.Add(new MenuItem { Header = $"日出 {Weather.Sunrise:H:mm}　日落 {Weather.Sunset:H:mm}", IsEnabled = false });
        }
        else items.Add(new MenuItem { Header = Weather.Label == "點一下設定城市" ? "還沒設定城市" : Weather.Label, IsEnabled = false });
        dock.AddCity(items);
    }

    void UpdateVolume()
    {
        float level = Audio.Volume ?? 0;
        if (Audio.Muted) level = 0;
        var key = level <= 0 ? "M10.5,6 L14.5,10 M14.5,6 L10.5,10" : level < 0.4 ? "M10.5,6 A3,3 0 0 1 10.5,10" : "M10.5,6 A3,3 0 0 1 10.5,10 M12.4,4 A6,6 0 0 1 12.4,12";
        if (key != volumeKey) volume.Header = Glyph("M1.5,6 H4 L7.5,3 V13 L4,10 H1.5 Z " + (volumeKey = key));
    }

    /// <summary>目前能上網的連線種類：只算已連線且有預設閘道的網路卡。兩者都有時以有線為主，與 Windows 相同。</summary>
    static (bool Wired, bool Wifi) Connections()
    {
        try
        {
            var types = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0)
                .Select(n => n.NetworkInterfaceType).ToList();
            return (types.Any(t => t is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet), types.Contains(NetworkInterfaceType.Wireless80211));
        }
        catch (NetworkInformationException) { return default; }
    }

    void UpdateStatus()
    {
        bluetooth.Header = Glyph("M4.5,5 L11.5,11 L8,14 V2 L11.5,5 L4.5,11", Wireless.BluetoothOn() ? 1 : 0.35);
        var (wired, wifi) = Connections();
        network.Header = wired ? Glyph("M4.5,4.5 L1,8 L4.5,11.5 M11.5,4.5 L15,8 L11.5,11.5 M5.6,8 H5.61 M8,8 H8.01 M10.4,8 H10.41") : Wifi(100, wifi ? 1 : 0.35);
        network.ToolTip = wired ? "有線網路" : wifi ? "Wi‑Fi 已連線" : "未連線";

        var (percent, charging) = Shell.Battery();
        battery.Visibility = percent < 0 || settings.HiddenItems.Contains("電池") ? Visibility.Collapsed : Visibility.Visible;
        if (percent < 0) return;
        double width = 15.0 * percent / 100;
        var cell = new Canvas { Width = 24, Height = 16 };
        cell.Children.Add(Glyph("M3.5,3.5 H18 A2.5,2.5 0 0 1 20.5,6 V10 A2.5,2.5 0 0 1 18,12.5 H3.5 A2.5,2.5 0 0 1 1,10 V6 A2.5,2.5 0 0 1 3.5,3.5 Z M22.6,6.8 V9.2", 0.6));
        cell.Children.Add(new Rectangle
        {
            Width = Math.Max(2, width), Height = 5.4, RadiusX = 1.2, RadiusY = 1.2, Margin = new(3.2, 5.3, 0, 0),
            Fill = charging ? Brushes.LimeGreen : percent <= 20 ? Brushes.OrangeRed : Foreground,
        });
        battery.Header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { new TextBlock { Text = $"{percent}%", FontSize = 12, Margin = new(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center }, cell },
        };
    }

    // ───── 選單 ─────

    void SystemMenu(ItemCollection items)
    {
        items.Add("關於 MiniDock", Updater.About);
        items.Add("關於這台電腦", () => Shell.Launch("ms-settings:about"));
        items.Add("系統設定", () => Shell.Launch("ms-settings:"));
        items.Add("工作管理員", () => Shell.Launch("taskmgr.exe"));
        bool utc = Shell.ClockIsUtc;
        items.Add("與 macOS 雙系統時間一致", () => Shell.SetClockUtc(!utc), utc);
        items.Add(new Separator());
        dock.AddSettings(items);
        items.Add(new Separator());
        items.Add("鎖定", () => Shell.LockWorkStation());
        items.Add("睡眠", () => Shell.SetSuspendState(false, false, false));
        items.Add("重新啟動⋯", () => Power("重新啟動", "/r /t 0"));
        items.Add("關機⋯", () => Power("關機", "/s /t 0"));
    }

    /// <summary>不加 /f：有未儲存的文件時，Windows 會先詢問。</summary>
    static void Power(string name, string arguments)
    {
        if (MessageBox.Show($"確定要{name}嗎？", "MiniDock", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
            Shell.Launch("shutdown.exe", arguments);
    }

    void AppMenu(ItemCollection items)
    {
        var (id, windows) = (targetId, TargetWindows());
        items.Add("開啟新視窗", () => Shell.Launch(id == "" ? "explorer.exe" : id));
        if (windows.Count > 0) items.Add("關閉所有視窗", () => windows.ForEach(Shell.Close));
    }

    void WindowMenu(ItemCollection items)
    {
        nint window = target;
        if (window == 0) { items.Add(new MenuItem { Header = "沒有使用中的視窗", IsEnabled = false }); return; }
        items.Add("最小化", () => Shell.Minimize(window));
        items.Add(Shell.IsZoomed(window) ? "還原" : "最大化", () => Shell.ToggleMaximize(window));
        items.Add("關閉", () => Shell.Close(window));
        items.Add(new Separator());
        foreach (var h in TargetWindows()) items.Add(Shell.WindowTitle(h), () => Shell.Activate(h), h == window);
    }

    Path Wifi(int signal, double opacity = 1) => Glyph("M8,13.2 H8.01 M6.3,11.2 A2.5,2.5 0 0 1 9.7,11.2" +
        (signal > 35 ? " M3.9,8.8 A5.8,5.8 0 0 1 12.1,8.8" : "") + (signal > 65 ? " M1.5,6.2 A9.2,9.2 0 0 1 14.5,6.2" : ""), opacity);

    /// <summary>先列出已知的結果，同時要求重新掃描，三秒後更新一次。</summary>
    async void WifiMenu(ItemCollection items, bool scan)
    {
        var (networks, denied) = Wireless.Networks(scan);
        bool wired = Connections().Wired;
        if (wired)
        {
            items.Add("有線網路", () => Shell.Launch("ms-settings:network-ethernet"), true);
            if (denied || networks.Count > 0) items.Add(new Separator());
        }
        if (denied) items.Add("開啟位置權限以顯示 Wi‑Fi", () => Shell.Launch("ms-settings:privacy-location"));
        else if (networks.Count == 0 && !wired) items.Add("找不到 Wi‑Fi 網路", () => { }).IsEnabled = false;
        foreach (var n in networks.Take(12))
            items.Add(Row(new Canvas { Width = 16, Height = 16, Children = { Wifi(n.Signal) } }, n.Name, n.Connected, n.Secured ? Glyph("M4.5,7.5 H11.5 V13 H4.5 Z M6,7.5 V5.5 A2,2 0 0 1 10,5.5 V7.5", 0.6) : null), () =>
            {
                if (n.Profile != "") { if (!n.Connected) Wireless.Connect(n.Profile); }
                else Shell.Launch("ms-availablenetworks:"); // 新網路的密碼交給 Windows 處理
            });
        items.Add(new Separator());
        items.Add("其他網路⋯", () => Shell.Launch("ms-availablenetworks:"));
        items.Add("網路設定", () => Shell.Launch("ms-settings:network"));
        items.Add("網路優化（WinOptSuite）", OpenWinOptSuite);
        if (!scan) return;
        await Task.Delay(3000);
        if (!network.IsSubmenuOpen) return;
        items.Clear();
        WifiMenu(items, false);
    }

    void OpenWinOptSuite()
    {
        if (!System.IO.File.Exists(settings.WinOptSuite))
        {
            var answer = MessageBox.Show("網路優化由 WinOptSuite 提供。已經下載了嗎？\n\n是：選擇程式的位置\n否：打開下載頁面", "MiniDock", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.No) Shell.Launch("https://github.com/mic1491/WinOptSuite/releases");
            if (answer != MessageBoxResult.Yes) return;
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "選擇 WinOptSuite", Filter = "程式|*.exe" };
            if (dialog.ShowDialog() != true) return;
            settings.WinOptSuite = dialog.FileName;
            settings.Save();
        }
        Shell.Launch(settings.WinOptSuite);
    }

    void BluetoothMenu(ItemCollection items)
    {
        var devices = Wireless.BluetoothDevices();
        if (devices.Count == 0) items.Add(Wireless.BluetoothOn() ? "沒有已配對的裝置" : "藍牙已關閉", () => { }).IsEnabled = false;
        foreach (var (name, connected) in devices) items.Add(name, () => Shell.Launch("ms-settings:bluetooth"), connected);
        items.Add(new Separator());
        items.Add("藍牙設定", () => Shell.Launch("ms-settings:bluetooth"));
    }

    /// <summary>「圖示＋名稱＋勾選」的選單列。</summary>
    static StackPanel Row(UIElement icon, string name, bool isChecked, UIElement? tail = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, new TextBlock { Text = isChecked ? name + "  ✓" : name, Margin = new(9, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center } } };
        if (tail != null) row.Children.Add(tail);
        return row;
    }

    /// <summary>Windows 的虛擬桌面。</summary>
    void DesktopMenu(ItemCollection items)
    {
        dock.AddDesktop(items);
        items.Add(new Separator());
        items.Add("顯示所有桌面與視窗", () => Shell.WinKey('\t'));
        items.Add("新增桌面", () => Shell.WinKey('D', true));
        items.Add(new Separator());
        items.Add("切換到左邊的桌面", () => Shell.WinKey('\x25', true));
        items.Add("切換到右邊的桌面", () => Shell.WinKey('\x27', true));
        items.Add(new Separator());
        items.Add("關閉目前的桌面", () => Shell.WinKey('\x73', true)); // F4；視窗會移到相鄰的桌面
    }

    void VolumeMenu(ItemCollection items)
    {
        var slider = new Slider { Maximum = 1, Value = Audio.Volume ?? 0, Width = 200, IsMoveToPointEnabled = true };
        slider.ValueChanged += (_, _) => { Audio.Volume = (float)slider.Value; Audio.Muted = false; UpdateVolume(); };
        items.Add(new MenuItem { Header = slider, StaysOpenOnClick = true });
        items.Add("靜音", () => { Audio.Muted = !Audio.Muted; UpdateVolume(); }, Audio.Muted);
        items.Add(new Separator());
        items.Add("音效設定", () => Shell.Launch("ms-settings:sound"));
    }

    void ControlMenu(ItemCollection items) => Panel(items, control, close => center = new(Shell.DarkMode, Connections().Wired, close));

    void InputMenu(ItemCollection items)
    {
        // 等焦點回到原視窗後再切換
        void Later(object header, Action action, bool isChecked = false) =>
            items.Add(header, () => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, action), isChecked);

        var methods = InputMethod.Enabled();
        foreach (var method in methods)
            Later(Row(Badge(method.Badge), method.Name, method.IsActive), method.Activate);
        if (methods.Count == 0) Later("下一個輸入法", () => Shell.WinKey(' '));
        if (native != null)
        {
            items.Add(new Separator());
            Later(native == true ? "切換為英文" : "切換為中文", () => Shell.ToggleInputMode(target));
        }
        items.Add(new Separator());
        items.Add("輸入法設定", () => Shell.Launch("ms-settings:regionlanguage"));
    }

    static void GoMenu(ItemCollection items)
    {
        foreach (var (name, folder) in new[] { ("應用程式", "AppsFolder"), ("桌面", "Desktop"), ("文件", "Personal"), ("下載", "Downloads"), ("圖片", "My Pictures"), ("本機", "MyComputerFolder"), ("控制台", "ControlPanelFolder"), ("資源回收筒", "RecycleBinFolder") })
            items.Add(name, () => Shell.Launch("shell:" + folder));
    }

    List<nint> TargetWindows() =>
        [.. Shell.Windows().Where(w => w.Id.Equals(targetId, StringComparison.OrdinalIgnoreCase)).Select(w => w.Hwnd)];

    // ───── 元件 ─────

    static MenuItem Button(object? header, Action action)
    {
        var item = new MenuItem { Header = header, Padding = new(9, 0, 9, 0), Margin = new(1, 0, 1, 0), Height = 23 };
        item.Click += (_, e) => { if (e.OriginalSource == item) action(); };
        return item;
    }

    /// <summary>每次打開才產生內容，所以永遠是最新狀態。</summary>
    MenuItem Header(object header, Action<ItemCollection> fill)
    {
        var item = Button(header, () => { });
        item.Items.Add(new Separator()); // 有子項目才會被視為選單
        item.SubmenuOpened += (_, _) =>
        {
            item.Items.Clear();
            fill(item.Items);
            Dispatcher.BeginInvoke(() => Shell.SetForegroundWindow(handle)); // 否則點選單外面時不會關閉；等彈出視窗建好再切換
        };
        // 滑到隔壁選單時也會觸發，所以稍後確認全部關閉了，才把焦點還給原視窗
        item.SubmenuClosed += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
        {
            if (((Menu)item.Parent).Items.OfType<MenuItem>().Any(i => i.IsSubmenuOpen)) return;
            if (Shell.GetForegroundWindow() == handle && target != 0 && !Shell.IsIconic(target)) Shell.SetForegroundWindow(target);
        });
        return item;
    }

    /// <summary>輸入法圖示：實心圓角方塊加一個字。</summary>
    Border Badge(string text) => new()
    {
        MinWidth = 19, Height = 16, CornerRadius = new(4), Background = Foreground, Padding = new(3, 0, 3, 0),
        Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.Bold, Foreground = badgeText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
    };

    Path Glyph(string data, double opacity = 1)
    {
        var path = new Path
        {
            Data = Geometry.Parse(data), StrokeThickness = 1.5, Opacity = opacity, Height = 16,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        };
        path.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = this });
        return path;
    }
}

static class Menus
{
    /// <summary>選單樣式。頂層項目和選單內的項目共用同一個範本；不載入整套內建佈景，比較省記憶體。</summary>
    public static ResourceDictionary Theme(bool dark) => (ResourceDictionary)System.Windows.Markup.XamlReader.Parse("""
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Style x:Key="Panel" TargetType="Border">
            <Setter Property="Margin" Value="12,4,12,16" /><Setter Property="Padding" Value="5" /><Setter Property="MinWidth" Value="180" />
            <Setter Property="CornerRadius" Value="10" /><Setter Property="Background" Value="BACK" />
            <Setter Property="BorderThickness" Value="1" /><Setter Property="BorderBrush" Value="#30808080" />
            <Setter Property="Effect"><Setter.Value><DropShadowEffect BlurRadius="14" ShadowDepth="3" Direction="270" Opacity="0.3" /></Setter.Value></Setter>
          </Style>
          <Style x:Key="{x:Static MenuItem.SeparatorStyleKey}" TargetType="Separator">
            <Setter Property="Template"><Setter.Value><ControlTemplate><Border Height="1" Margin="10,5" Background="#40808080" /></ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style TargetType="MenuItem">
            <Setter Property="Padding" Value="10,6" /><Setter Property="Foreground" Value="FORE" /><Setter Property="FocusVisualStyle" Value="{x:Null}" />
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="MenuItem">
              <Grid Background="Transparent">
                <Border x:Name="Hover" CornerRadius="6" Background="#808080" Opacity="0" />
                <ContentPresenter x:Name="Text" ContentSource="Header" Margin="{TemplateBinding Padding}" VerticalAlignment="Center" />
                <Popup x:Name="PART_Popup" Placement="Bottom" HorizontalOffset="-12" AllowsTransparency="True" Focusable="False"
                       IsOpen="{Binding IsSubmenuOpen, RelativeSource={RelativeSource TemplatedParent}}">
                  <Border Style="{StaticResource Panel}"><ScrollViewer VerticalScrollBarVisibility="Hidden" Focusable="False"><ItemsPresenter /></ScrollViewer></Border>
                </Popup>
              </Grid>
              <ControlTemplate.Triggers>
                <Trigger Property="Role" Value="SubmenuHeader"><Setter TargetName="PART_Popup" Property="Placement" Value="Right" /></Trigger>
                <Trigger Property="IsHighlighted" Value="True"><Setter TargetName="Hover" Property="Opacity" Value="0.35" /></Trigger>
                <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Text" Property="Opacity" Value="0.5" /></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style TargetType="Slider">
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Slider">
              <Border Height="22" CornerRadius="11" Background="#40808080" Padding="1">
                <Track x:Name="PART_Track">
                  <Track.DecreaseRepeatButton><RepeatButton Command="Slider.DecreaseLarge" Focusable="False">
                    <RepeatButton.Template><ControlTemplate><Border CornerRadius="10,0,0,10" Margin="0,0,-10,0" Background="#0A84FF" /></ControlTemplate></RepeatButton.Template>
                  </RepeatButton></Track.DecreaseRepeatButton>
                  <Track.Thumb><Thumb><Thumb.Template><ControlTemplate><Ellipse Width="20" Height="20" Fill="White" Stroke="#30000000" /></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
                </Track>
              </Border>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
          <Style TargetType="ContextMenu">
            <Setter Property="HasDropShadow" Value="True" /><Setter Property="FontSize" Value="13" />
            <Setter Property="FontFamily" Value="Segoe UI Variable Text, Segoe UI, Microsoft JhengHei UI" />
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ContextMenu">
              <Border Style="{StaticResource Panel}"><ScrollViewer VerticalScrollBarVisibility="Hidden" Focusable="False"><ItemsPresenter /></ScrollViewer></Border>
            </ControlTemplate></Setter.Value></Setter>
          </Style>
        </ResourceDictionary>
        """.Replace("BACK", dark ? "#2B2B2E" : "#FAFAFA").Replace("FORE", dark ? "White" : "#19191C"));

    public static MenuItem Add(this ItemCollection items, object header, Action action, bool isChecked = false)
    {
        var item = new MenuItem { Header = header is not string text ? header : new TextBlock { Text = isChecked ? text + "  ✓" : text, MaxWidth = 320, TextTrimming = TextTrimming.CharacterEllipsis } };
        item.Click += (_, _) => action();
        items.Add(item);
        return item;
    }

    public static void AddSlider(this ItemCollection items, string text, double minimum, double maximum, double value, Action<double> changed)
    {
        var slider = new Slider { Minimum = minimum, Maximum = maximum, Value = value, Width = 130, IsMoveToPointEnabled = true };
        slider.ValueChanged += (_, e) => changed(e.NewValue);
        items.Add(new MenuItem { StaysOpenOnClick = true, Header = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = text, Width = 62, VerticalAlignment = VerticalAlignment.Center }, slider } } });
    }
}
