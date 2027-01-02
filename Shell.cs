using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace MiniDock;

/// <summary>所有 Windows API 呼叫。程式以 Id 識別：exe 路徑，或 shell:AppsFolder\AUMID（市集 App）。</summary>
static class Shell
{
    const string Apps = @"shell:AppsFolder\";
    public const string Launcher = "minidock:apps", RecycleBin = "shell:RecycleBinFolder", Computer = "shell:MyComputerFolder", ControlPanel = "shell:ControlPanelFolder",
        SettingsApp = Apps + "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";

    // ───── 視窗 ─────

    /// <summary>列出工作列會顯示的視窗，依 Z 順序由上到下。</summary>
    public static List<(nint Hwnd, string Id)> Windows()
    {
        var list = new List<(nint, string)>();
        EnumWindows((h, _) =>
        {
            long ex = GetWindowLongPtr(h, -20);
            bool tool = (ex & 0x80) != 0, app = (ex & 0x40000) != 0, noActivate = (ex & 0x08000000) != 0;
            if (IsWindowVisible(h) && GetWindowTextLength(h) > 0 && !tool
                && (app || (GetWindow(h, 4) == 0 && !noActivate))
                && (DwmGetWindowAttribute(h, 14, out int cloaked, 4) != 0 || cloaked == 0)
                && AppId(h) is { } id)
                list.Add((h, id));
            return true;
        }, 0);
        return list;
    }

    static string? AppId(nint hwnd)
    {
        GetWindowThreadProcessId(hwnd, out int pid);
        if (pid == Environment.ProcessId) return null;
        nint process = OpenProcess(0x1000, false, pid);
        if (process == 0) return null;
        try
        {
            var text = new StringBuilder(1024);
            int length = text.Capacity;
            if (GetApplicationUserModelId(process, ref length, text) == 0) return Apps + text;
            length = text.Capacity;
            if (!QueryFullProcessImageName(process, 0, text, ref length)) return null;
            var path = text.ToString();
            return path.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase) ? FrameAppId(hwnd) : path;
        }
        finally { CloseHandle(process); }
    }

    /// <summary>UWP 視窗都屬於 ApplicationFrameHost，真正的 App 要從視窗屬性讀。</summary>
    static string? FrameAppId(nint hwnd)
    {
        var iid = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) != 0) return null;
        var key = new PropertyKey { Format = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };
        store.GetValue(ref key, out var value);
        var id = value.Type == 31 ? Marshal.PtrToStringUni(value.Data) : null;
        PropVariantClear(ref value);
        Marshal.ReleaseComObject(store);
        return id is null ? null : Apps + id;
    }

    public static void Activate(nint hwnd)
    {
        if (IsIconic(hwnd)) ShowWindowAsync(hwnd, 9);
        SetForegroundWindow(hwnd);
    }

    public static void Minimize(nint hwnd) => ShowWindowAsync(hwnd, 6);
    public static void Close(nint hwnd) => PostMessage(hwnd, 0x10, 0, 0);

    /// <summary>不搶焦點、不出現在 Alt+Tab；clickThrough = 滑鼠直接穿過；typing = 要能打字，所以可以取得焦點。</summary>
    public static void MakeOverlay(nint hwnd, bool clickThrough = false, bool typing = false) =>
        SetWindowLongPtr(hwnd, -20, GetWindowLongPtr(hwnd, -20) | (typing ? 0 : 0x08000000) | 0x80 | (clickThrough ? 0x20 : 0));

    /// <summary>請 Windows 告知哪個視窗正在工作列上閃爍（有新訊息）。公開 API，不需注入。</summary>
    public static void WatchFlash(nint hwnd, Action<nint> flashed)
    {
        int message = RegisterWindowMessage("SHELLHOOK");
        RegisterShellHookWindow(hwnd);
        System.Windows.Interop.HwndSource.FromHwnd(hwnd)!.AddHook((nint h, int msg, nint w, nint l, ref bool handled) =>
        {
            if (msg == 0x219) Drives.Changed(); // WM_DEVICECHANGE
            if (msg == message && w == 0x8006 && l != GetForegroundWindow()) flashed(l);
            return 0;
        });
    }

    /// <summary>視窗的實際範圍（像素，不含陰影）；最小化則為空。</summary>
    public static Rect Bounds(nint hwnd)
    {
        if (IsIconic(hwnd)) return Rect.Empty;
        if (DwmGetWindowAttribute(hwnd, 9, out RECT r, 16) != 0) GetWindowRect(hwnd, out r);
        return r.ToRect();
    }

    /// <summary>前景是否為全螢幕遊戲／影片：蓋滿主螢幕、沒有標題列，且不是桌面。</summary>
    public static bool IsFullscreen() =>
        ActiveApp() is ({ } h and not 0, _) && (GetWindowLongPtr(h, -16) & 0xC00000) != 0xC00000 && Bounds(h).Contains(DockScreen().Screen);

    /// <summary>使用中的程式；桌面為 (0, "")，工作列或 MiniDock 自己則為 null（沿用上一個）。</summary>
    public static (nint, string)? ActiveApp()
    {
        nint h = GetForegroundWindow();
        var name = new StringBuilder(64);
        GetClassName(h, name, 64);
        if (name.ToString() is "Progman" or "WorkerW" or "#32769") return (0, "");
        return h == 0 || name.ToString() == "Shell_TrayWnd" || AppId(h) is not { } id ? null : (h, id);
    }

    public static string WindowTitle(nint hwnd)
    {
        var text = new StringBuilder(256);
        GetWindowText(hwnd, text, 256);
        return text.ToString();
    }

    public static void ToggleMaximize(nint hwnd) => ShowWindowAsync(hwnd, IsZoomed(hwnd) ? 9 : 3);

    public static void RoundCorners(nint hwnd) { int round = 2; DwmSetWindowAttribute(hwnd, 33, ref round, 4); } // Windows 11

    /// <summary>把 source 的即時畫面等比例顯示在 hwnd 的 area（像素）中央；失敗則傳回 0。</summary>
    public static nint ShowThumbnail(nint hwnd, nint source, Rect area)
    {
        if (DwmRegisterThumbnail(hwnd, source, out nint id) != 0) return 0;
        if (DwmQueryThumbnailSourceSize(id, out var size) != 0 || size.X <= 0 || size.Y <= 0) return id;
        double k = Math.Min(area.Width / size.X, area.Height / size.Y), x = area.X + (area.Width - size.X * k) / 2, y = area.Y + (area.Height - size.Y * k) / 2;
        var properties = new THUMBNAIL { Flags = 1 | 8, Visible = 1, Target = new() { L = (int)x, T = (int)y, R = (int)(x + size.X * k), B = (int)(y + size.Y * k) } };
        DwmUpdateThumbnailProperties(id, ref properties);
        return id;
    }

    public static void HideThumbnail(nint id) { if (id != 0) DwmUnregisterThumbnail(id); }

    // ───── 螢幕、滑鼠、工作列 ─────

    static string screen = "";
    static nint monitor;
    static long checkedAt;

    /// <summary>選好的螢幕；沒有接上時暫時用主要螢幕，接回來 2 秒內會再找到。</summary>
    public static nint DockMonitor
    {
        get
        {
            if (screen == "") return MonitorFromPoint(default, 1);
            if (Environment.TickCount64 - checkedAt < 2000 && Info(monitor) != null) return monitor;
            checkedAt = Environment.TickCount64;
            var all = Monitors();
            // 換了插孔時識別碼的後半會變，改用相同型號
            return monitor = all.Find(m => m.Id == screen) is { Handle: not 0 } exact ? exact.Handle
                : all.Find(m => m.Id.Split('#').ElementAtOrDefault(1) is { } model && model == screen.Split('#').ElementAtOrDefault(1)) is { Handle: not 0 } same ? same.Handle
                : MonitorFromPoint(default, 1);
        }
    }

    public static void UseScreen(string id) => (screen, checkedAt) = (id, -9999);

    /// <summary>目前接著的螢幕。</summary>
    public static List<(nint Handle, string Id, string Name)> Monitors()
    {
        var list = new List<(nint, string, string)>();
        EnumDisplayMonitors(0, 0, (m, _, _, _) =>
        {
            if (Info(m) is not { } info) return true;
            var device = new DISPLAYDEVICE { Size = Marshal.SizeOf<DISPLAYDEVICE>() };
            var id = EnumDisplayDevices(info.Device, 0, ref device, 1) && device.Id != "" ? device.Id : info.Device;
            var r = info.Monitor.ToRect();
            list.Add((m, id, $"{r.Width} × {r.Height}{((info.Flags & 1) != 0 ? "（主要）" : "")}"));
            return true;
        }, 0);
        return list;
    }

    static MONITORINFO? Info(nint monitor)
    {
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        return GetMonitorInfo(monitor, ref info) ? info : null;
    }

    /// <summary>Dock 所在螢幕的範圍（像素）與縮放比例。</summary>
    public static (Rect Screen, Rect Work, double Dpi) DockScreen()
    {
        nint m = DockMonitor;
        var info = Info(m) ?? default;
        return (info.Monitor.ToRect(), info.Work.ToRect(), GetDpiForMonitor(m, 0, out int dpi, out _) == 0 ? dpi / 96.0 : 1);
    }

    /// <summary>把視窗放到 Dock 所在螢幕的指定位置（DIP）。WPF 會用視窗「目前」的縮放比例換算，
    /// 所以先用像素移到目標螢幕，等它換成那台螢幕的比例後再設定。已經在定位時傳回 false。</summary>
    public static bool Place(Window window, Rect r, double dpi)
    {
        nint hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        static bool Same(double a, double b) => Math.Abs(a - b) < 0.5;
        if (hwnd != 0)
        {
            if (Same(window.Left, r.X) && Same(window.Top, r.Y) && Same(window.Width, r.Width) && Same(window.Height, r.Height)
                && System.Windows.Media.VisualTreeHelper.GetDpi(window).DpiScaleX == dpi) return false;
            SetWindowPos(hwnd, 0, (int)Math.Round(r.X * dpi), (int)Math.Round(r.Y * dpi), (int)Math.Round(r.Width * dpi), (int)Math.Round(r.Height * dpi), 0x14); // 不改順序與焦點
        }
        (window.Left, window.Top, window.Width, window.Height) = (r.X, r.Y, r.Width, r.Height);
        if (hwnd == 0) window.SourceInitialized += (_, _) => Place(window, r, dpi);
        return true;
    }

    public static Point Cursor() { GetCursorPos(out var p); return new(p.X, p.Y); }

    /// <summary>電量百分比（沒有電池為 -1）與是否接上電源。</summary>
    public static (int Percent, bool Charging) Battery()
    {
        var s = new byte[12];
        return GetSystemPowerStatus(s) && (s[1] & 128) == 0 && s[2] <= 100 ? (s[2], s[0] == 1) : (-1, false);
    }

    /// <summary>送出 Win（+ Ctrl）+ 按鍵，用來操作系統自己的面板與虛擬桌面。</summary>
    public static void WinKey(char key, bool ctrl = false)
    {
        int extended = key is '\x25' or '\x27' ? 1 : 0; // 方向鍵
        keybd_event(0x5B, 0, 0, 0);
        if (ctrl) keybd_event(0x11, 0, 0, 0);
        keybd_event((byte)key, 0, extended, 0);
        keybd_event((byte)key, 0, extended | 2, 0);
        if (ctrl) keybd_event(0x11, 0, 2, 0);
        keybd_event(0x5B, 0, 2, 0);
    }

    /// <summary>通知與行事曆面板。</summary>
    public static void OpenCalendar() => WinKey(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? 'N' : 'A');

    // ───── 常駐圖示 ─────

    static nint TrayPanel => FindWindow("TopLevelWindowForOverflowXamlIsland", null) is var h and not 0 ? h : FindWindow("NotifyIconOverflowWindow", null); // Win11／Win10

    static bool opening, watching;
    static long closing;     // 開始關閉面板的時間，0 表示沒有在關閉
    static nint beforeTray; // 打開面板前正在使用的視窗
    public static bool TrayPanelOpen => opening || IsWindowVisible(TrayPanel);

    /// <summary>叫出 Windows 自己的「隱藏的圖示」面板並移到指定的右上角（像素）；已經打開就關閉。</summary>
    public static async void ToggleTrayPanel(int right, int top)
    {
        if (opening || closing != 0) return;
        nint bar = FindWindow("Shell_TrayWnd", null);
        bool win11 = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        if (IsWindowVisible(TrayPanel))
        {
            if (!watching) { await Task.Run(() => PressTrayButton(bar)); return; } // 從 Windows 工作列打開的
            closing = Environment.TickCount64;
            Fade(TrayPanel, true); // 馬上看不見；焦點還給原本的程式，Windows 就會關閉面板
            SetForegroundWindow(beforeTray);
            return;
        }
        if (GetForegroundWindow() is var active && active != bar) beforeTray = active;
        else SetForegroundWindow(beforeTray); // 焦點已經在工作列上時，Win+B 不會展開它
        opening = watching = true; // 面板出現前，不要把工作列藏回去
        try
        {
            if (!IsWindowVisible(bar)) { Fade(bar, true); ShowWindowAsync(bar, 8); } // 工作列被隱藏時收不到按鍵；以全透明的狀態叫出，面板關閉後再藏起來
            for (int i = 0; i < 20 && !IsWindowVisible(bar); i++) await Task.Delay(10);
            Fade(TrayPanel, true); // Windows 會先把它放在工作列旁邊，移到定位後才讓人看到
            // 展開自動隱藏的工作列。Win11 用切換焦點的方式：用鍵盤的話，Windows 會選取第一個圖示並冒出它的說明
            if (win11) SetForegroundWindow(bar);
            else
            {
                WinKey('B');
                await Task.Delay(120);
                keybd_event(0x0D, 0, 0, 0);
                keybd_event(0x0D, 0, 2, 0);
            }
            // 按鈕要等工作列展開才會出現，剛展開時按了也可能沒反應，所以沒打開就再按；沒有隱藏的圖示時什麼都不會發生
            int retries = 0;
            for (long start = Environment.TickCount64; !IsWindowVisible(TrayPanel) && Environment.TickCount64 - start < 1500;)
            {
                bool pressed = win11 && await Task.Run(() => PressTrayButton(bar));
                for (int i = 0; i < (pressed ? 12 : 1) && !IsWindowVisible(TrayPanel); i++) await Task.Delay(15);
                if (!win11 || IsWindowVisible(TrayPanel) || Environment.TickCount64 - start < 350 * (retries + 1)) continue;
                if (++retries == 3) { WinKey('B'); continue; }
                SetForegroundWindow(beforeTray); // 工作列沒有反應，重新切換一次
                await Task.Delay(30);
                SetForegroundWindow(bar);
            }
            bool tips = false; // 滑鼠移進面板後才讓說明氣泡出現
            while (IsWindowVisible(TrayPanel)) // 打開期間 Windows 可能又把它移回下方
            {
                nint panel = TrayPanel;
                GetWindowRect(panel, out var r);
                int left = right - (r.R - r.L);
                if (r.L != left || r.T != top) SetWindowPos(panel, -1, left, top, 0, 0, 0x11); // 只移動，不改大小與焦點
                else if (opening) { Fade(panel, false); opening = false; }
                FadeTips(bar, tips |= GetCursorPos(out var p) && p.X >= r.L && p.X < r.R && p.Y >= r.T && p.Y < r.B);
                await Task.Delay(15);
                if (closing != 0 && Environment.TickCount64 - closing > 600) { closing = Environment.TickCount64; await Task.Run(() => PressTrayButton(bar)); }
            }
        }
        finally
        {
            if (GetForegroundWindow() == bar) SetForegroundWindow(beforeTray); // 焦點留在工作列上的話，下方會冒出按鈕的提示文字
            Fade(TrayPanel, false);
            FadeTips(bar, true);
            (opening, watching, closing) = (false, false, 0);
        }
    }

    /// <summary>顯示或藏起檔案總管的說明氣泡：面板打開時焦點在第一個圖示上，Windows 會自己冒出它的說明。</summary>
    static void FadeTips(nint bar, bool show)
    {
        GetWindowThreadProcessId(bar, out int explorer);
        for (nint tip = 0; (tip = FindWindowEx(0, tip, "Xaml_WindowedPopupClass", null)) != 0;)
            if (GetWindowThreadProcessId(tip, out int owner) != 0 && owner == explorer && (!show || (GetWindowLongPtr(tip, -20) & 0x80000) != 0)) Fade(tip, !show);
    }

    /// <summary>直接按 Win11 工作列上「顯示隱藏的圖示」。</summary>
    static bool PressTrayButton(nint bar)
    {
        try
        {
            var button = AutomationElement.FromHandle(bar).FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ClassNameProperty, "SystemTray.NormalButton"),
                new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemTrayIcon")));
            (button?.GetCurrentPattern(InvokePattern.Pattern) as InvokePattern)?.Invoke();
            return button != null;
        }
        catch { return false; } // 檔案總管正在重啟
    }

    // ───── 輸入法 ─────

    public static int KeyboardLanguage(nint hwnd) => (int)GetKeyboardLayout(GetWindowThreadProcessId(hwnd, out _)) & 0xFFFF;

    /// <summary>輸入法是否在中文（母語）模式；讀不到則為 null。</summary>
    public static bool? ImeNative(nint hwnd) => ImeControl(hwnd, 1, 0, out nint mode) ? (mode & 1) != 0 : null;

    public static void ToggleInputMode(nint hwnd)
    {
        if (ImeControl(hwnd, 1, 0, out nint mode)) ImeControl(hwnd, 2, mode ^ 1, out _);
    }

    /// <summary>有逾時限制，對方當機時不會拖住 MiniDock。</summary>
    static bool ImeControl(nint hwnd, nint command, nint value, out nint result)
    {
        result = 0;
        nint ime = ImmGetDefaultIMEWnd(hwnd);
        return ime != 0 && SendMessageTimeout(ime, 0x283, command, value, 2, 50, out result) != 0;
    }

    // ───── 桌面圖示 ─────

    static nint DesktopView
    {
        get
        {
            nint view = FindWindowEx(FindWindow("Progman", null), 0, "SHELLDLL_DefView", null);
            for (nint w = 0; view == 0 && (w = FindWindowEx(0, w, "WorkerW", null)) != 0;) view = FindWindowEx(w, 0, "SHELLDLL_DefView", null);
            return view;
        }
    }

    /// <summary>與桌面右鍵「檢視 → 顯示桌面圖示」是同一個設定，所以沒有 MiniDock 也能還原。</summary>
    public static bool DesktopIcons => IsWindowVisible(FindWindowEx(DesktopView, 0, "SysListView32", null));
    public static void ToggleDesktopIcons() => PostMessage(DesktopView, 0x111, 0x7402, 0);

    static bool IsDesktop(nint hwnd)
    {
        var name = new StringBuilder(64);
        GetClassName(hwnd, name, 64);
        return name.ToString() is "Progman" or "WorkerW";
    }

    /// <summary>桌面是否疊在這個視窗上面（按了 Win+D）。</summary>
    public static bool CoveredByDesktop(nint hwnd)
    {
        for (nint h = hwnd; (h = GetWindow(h, 3)) != 0;) if (IsWindowVisible(h) && IsDesktop(h)) return true;
        return false;
    }

    /// <summary>這個視窗下面是否還有程式視窗（最小化的不算）。</summary>
    public static bool IsAboveAny(nint hwnd, HashSet<nint> apps)
    {
        for (nint h = hwnd; (h = GetWindow(h, 2)) != 0;) if (apps.Contains(h) && !IsIconic(h)) return true;
        return false;
    }

    /// <summary>放到所有視窗的最底層；below 不為 0 時，改放在那個最上層視窗的下面。</summary>
    public static void PutOnDesktop(nint hwnd, nint below = 0)
    {
        SetWindowLongPtr(hwnd, -8, 0); // WPF 會加上隱藏的擁有者視窗，而視窗不能排在擁有者下面
        if (below == 0) SetWindowPos(hwnd, -2, 0, 0, 0, 0, 0x13);
        SetWindowPos(hwnd, below == 0 ? 1 : below, 0, 0, 0, 0, 0x13);
    }

    /// <summary>由 Windows 搬移或複製：同名時會詢問，也能在檔案總管按 Ctrl+Z 復原。</summary>
    public static void Transfer(string[] files, string folder, bool move) => Media.Background(() =>
    {
        var operation = new FILEOPERATION { Function = move ? 1 : 2, From = string.Join('\0', files) + "\0\0", To = folder + "\0\0", Flags = 0x40 };
        SHFileOperation(ref operation);
    });

    // ───── 資源回收筒 ─────

    /// <summary>移到資源回收筒（可復原）；無法復原的位置，例如網路磁碟，Windows 會先警告。</summary>
    public static void Recycle(string[] files) => Media.Background(() =>
    {
        var operation = new FILEOPERATION { Function = 3, From = string.Join('\0', files) + "\0\0", Flags = 0x40 | 0x4000 };
        SHFileOperation(ref operation);
    });

    public static long RecycleBinCount()
    {
        var info = new RECYCLEINFO { Size = Marshal.SizeOf<RECYCLEINFO>() };
        return SHQueryRecycleBin(null, ref info) == 0 ? info.Count : 0;
    }

    /// <summary>由 Windows 自己詢問確認並顯示進度；放在另一個執行緒，刪除大量檔案時 Dock 不會卡住。</summary>
    public static void EmptyRecycleBin()
    {
        var thread = new Thread(() => SHEmptyRecycleBin(0, null, 0)) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    static Rect Bar(int message, nint hwnd, int edge = 0, Rect r = default, nint param = 0) => Bar(message, hwnd, edge, r, param, out _);

    static Rect Bar(int message, nint hwnd, int edge, Rect r, nint param, out nint result)
    {
        var d = new APPBARDATA
        {
            Size = Marshal.SizeOf<APPBARDATA>(), Hwnd = hwnd, Message = 0x8001, Edge = edge, Param = param,
            Rect = new() { L = (int)r.Left, T = (int)r.Top, R = (int)r.Right, B = (int)r.Bottom },
        };
        result = SHAppBarMessage(message, ref d);
        return d.Rect.ToRect();
    }

    public static bool TaskbarAutoHide
    {
        get { Bar(4, 0, 0, default, 0, out nint state); return (state & 1) != 0; }
        set => Bar(10, FindWindow("Shell_TrayWnd", null), param: value ? 1 : 2);
    }

    public static void HideTaskbar()
    {
        // 其他螢幕的工作列只有和 Dock 在同一台時才藏，Dock 移走後還原
        for (nint other = 0; (other = FindWindowEx(0, other, "Shell_SecondaryTrayWnd", null)) != 0;)
        {
            bool hide = MonitorFromWindow(other, 2) == DockMonitor;
            if (hide == !IsWindowVisible(other)) continue;
            Fade(other, hide);
            ShowWindowAsync(other, hide ? 0 : 8);
        }
        nint bar = FindWindow("Shell_TrayWnd", null);
        if (!IsWindowVisible(bar)) return;
        Fade(bar, true); // Windows 自己把它叫出來時（例如打開搜尋）也看不到
        TaskbarAutoHide = true; // 釋放它保留的螢幕空間
        ShowWindowAsync(bar, 0);
    }

    public static void ShowTaskbar(bool autoHide)
    {
        for (nint other = 0; (other = FindWindowEx(0, other, "Shell_SecondaryTrayWnd", null)) != 0;) { Fade(other, false); ShowWindowAsync(other, 8); }
        nint bar = FindWindow("Shell_TrayWnd", null);
        Fade(bar, false);
        ShowWindowAsync(bar, 5);
        TaskbarAutoHide = autoHide;
    }

    /// <summary>全透明，或還原成不透明。</summary>
    static void Fade(nint bar, bool hide)
    {
        if (bar == 0) return;
        nint style = GetWindowLongPtr(bar, -20);
        if (hide && (style & 0x80000) == 0) SetWindowLongPtr(bar, -20, style | 0x80000); // WS_EX_LAYERED
        SetLayeredWindowAttributes(bar, 0, (byte)(hide ? 0 : 255), 2);
    }

    /// <summary>在主螢幕上緣（1）或下緣（3）保留空間，最大化的視窗就不會和它重疊。</summary>
    public class AppBar(nint hwnd, int edge)
    {
        nint taskbar;
        Rect placed;

        public Rect Reserve(double height)
        {
            nint current = FindWindow("Shell_TrayWnd", null);
            if (current != 0 && current != taskbar) { (taskbar, placed) = (current, default); Bar(0, hwnd); } // 檔案總管重啟後要重新登記
            var r = DockScreen().Screen;
            Rect Strip() => new(r.X, edge == 1 ? r.Y : r.Bottom - height, r.Width, height);
            r = Bar(2, hwnd, edge, Strip()); // 避開工作列
            r = Strip();
            if (r != placed) Bar(3, hwnd, edge, placed = r);
            return r;
        }

        public void Release() { if (taskbar != 0) Bar(1, hwnd); taskbar = 0; }
    }

    // ───── 程式 ─────

    public static bool Launch(string id, string arguments = "", string verb = "")
    {
        try
        {
            Process.Start(new ProcessStartInfo(id)
            {
                UseShellExecute = true,
                Arguments = arguments,
                Verb = verb,
                WorkingDirectory = (File.Exists(id) ? Path.GetDirectoryName(id) : null) ?? "",
            })?.Dispose();
            return true;
        }
        catch { return false; } // 程式已移除，或使用者取消 UAC
    }

    const string TimeKey = @"SYSTEM\CurrentControlSet\Control\TimeZoneInformation";

    /// <summary>主機板時鐘是否存世界標準時間。macOS 與 Linux 都這樣存，Windows 預設存當地時間，所以雙系統切換後會差幾個小時。</summary>
    public static bool ClockIsUtc
    {
        get { using var key = Registry.LocalMachine.OpenSubKey(TimeKey); return key?.GetValue("RealTimeIsUniversal") is 1 or 1L; }
    }

    /// <summary>改設定後立即對時。會跳出 Windows 的系統管理員確認。</summary>
    public static void SetClockUtc(bool on) => Launch("cmd.exe",
        $@"/c reg {(on ? "add" : "delete")} HKLM\{TimeKey} /v RealTimeIsUniversal {(on ? "/t REG_DWORD /d 1 " : "")}/f & net start w32time & w32tm /resync /force", "runas");

    /// <summary>第一次執行：沿用工作列的釘選，再加上資源回收筒。</summary>
    public static List<string> DefaultPins()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        var links = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.lnk").Select(Resolve) : [];
        return [.. links.Prepend(explorer).Append(RecycleBin).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>所有已安裝的程式（與開始功能表相同），依名稱排序，最前面是「本機」。</summary>
    public static List<(string Id, string Name)> InstalledApps()
    {
        var list = new List<(string Id, string Name)>();
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            foreach (dynamic item in shell.NameSpace("shell:AppsFolder").Items())
            {
                string name = item.Name, target = item.ExtendedProperty("System.Link.TargetParsingPath") as string ?? "";
                string arguments = item.ExtendedProperty("System.Link.Arguments") as string ?? "";
                bool exe = target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                if (target != "" && !exe && File.Exists(target) || name.Contains("解除安裝") || name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)) continue; // 說明文件、網址、移除程式
                list.Add((exe && arguments == "" && File.Exists(target) ? target : Apps + item.Path, name)); // 用 exe 路徑才能和執行中的視窗對應
            }
        }
        catch { } // 讀不到就只顯示已取得的項目
        return [(Computer, "本機"), .. list.OrderBy(a => a.Name, StringComparer.CurrentCulture)];
    }

    /// <summary>從檔案總管或桌面拖進來的項目，包含「本機」「控制台」這類沒有路徑的系統項目。</summary>
    public static List<string> DroppedIds(object data)
    {
        var ids = new List<string>();
        if (SHCreateShellItemArrayFromDataObject((System.Runtime.InteropServices.ComTypes.IDataObject)data, typeof(IShellItemArray).GUID, out var items) != 0) return ids;
        items.GetCount(out int count);
        for (int i = 0; i < count; i++)
        {
            items.GetItemAt(i, out var item);
            item.GetDisplayName(unchecked((int)0x80028000), out var name);
            ids.Add(name.StartsWith("::") ? "shell:" + name : Resolve(name));
        }
        return ids;
    }

    /// <summary>捷徑 → 目標 exe，這樣才能和執行中的視窗對應。</summary>
    public static string Resolve(string path)
    {
        if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return path;
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            string target = shell.CreateShortcut(path).TargetPath;
            if (File.Exists(target)) return target;
            return Path.GetFileName(path) == "File Explorer.lnk"
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe") : path;
        }
        catch { return path; }
    }

    public static string Name(string id)
    {
        if (id == Launcher) return "應用程式";
        if (Widgets.Name(id) is { } widget) return widget;
        try
        {
            if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && FileVersionInfo.GetVersionInfo(id).FileDescription?.Trim() is { Length: > 0 } description) return description;
            SHCreateItemFromParsingName(id, 0, typeof(IShellItem).GUID, out var item);
            ((IShellItem)item).GetDisplayName(0, out var name);
            return Path.GetExtension(name) is ".lnk" or ".exe" ? Path.GetFileNameWithoutExtension(name) : name;
        }
        catch { return Path.GetFileNameWithoutExtension(id); }
    }

    /// <summary>256px 圖示（預乘 Alpha）；照片與影片則為縮圖。</summary>
    public static BitmapSource? Icon(string id, int size = 256)
    {
        nint bitmap = 0;
        bool thumbnail = Media.IsPhoto(id) || Media.IsVideo(id);
        try
        {
            SHCreateItemFromParsingName(id, 0, typeof(IShellItemImageFactory).GUID, out var item);
            var factory = (IShellItemImageFactory)item;
            if (thumbnail)
                try { factory.GetImage(new() { X = size, Y = size }, 0x8, out bitmap); }
                catch { thumbnail = false; } // 沒有縮圖，改用一般圖示
            if (!thumbnail) factory.GetImage(new() { X = size, Y = size }, 0x4 | 0x1, out bitmap);
            var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, null);
            if (thumbnail) return new FormatConvertedBitmap(new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0), PixelFormats.Pbgra32, null, 0); // 縮圖的 Alpha 不可靠，一律視為不透明
            int w = source.PixelWidth, h = source.PixelHeight;
            var pixels = new byte[w * h * 4];
            source.CopyPixels(pixels, w * 4, 0);
            return BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, w * 4);
        }
        catch { return null; }
        finally { if (bitmap != 0) DeleteObject(bitmap); }
    }

    // ───── 系統設定 ─────

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool RunAtStartup
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("MiniDock") != null; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue("MiniDock", $"\"{Environment.ProcessPath}\""); else k.DeleteValue("MiniDock", false);
        }
    }

    public static bool DarkMode
    {
        get => Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is not 1;
        set
        {
            foreach (var name in new[] { "SystemUsesLightTheme", "AppsUseLightTheme" })
                Registry.SetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", name, value ? 0 : 1);
            SendNotifyMessage(0xFFFF, 0x1A, 0, "ImmersiveColorSet"); // 通知所有程式重新讀取
        }
    }

    public static string Wallpaper()
    {
        var path = new StringBuilder(260);
        SystemParametersInfo(0x73, 260, path, 0);
        return path.ToString();
    }

    // ───── P/Invoke ─────

    delegate bool EnumProc(nint hwnd, nint param);
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int L, T, R, B; public readonly Rect ToRect() => new(L, T, Math.Max(0, R - L), Math.Max(0, B - T)); }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFO { public int Size; public RECT Monitor, Work; public int Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAYDEVICE
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id, Key;
    }
    delegate bool MonitorProc(nint monitor, nint dc, nint rect, nint data);
    [StructLayout(LayoutKind.Sequential)] struct APPBARDATA { public int Size; public nint Hwnd; public int Message, Edge; public RECT Rect; public nint Param; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct THUMBNAIL { public int Flags; public RECT Target, Source; public byte Opacity; public int Visible, ClientOnly; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FILEOPERATION { public nint Hwnd; public int Function; public string From; public string? To; public ushort Flags; public int Aborted; public nint Mappings; public string? Title; }
    [StructLayout(LayoutKind.Sequential)] struct RECYCLEINFO { public int Size; public long Bytes, Count; }
    [StructLayout(LayoutKind.Sequential)] struct PropertyKey { public Guid Format; public int Id; }
    [StructLayout(LayoutKind.Sequential)] struct PropVariant { public short Type, R1, R2, R3; public nint Data, Data2; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore { void GetCount(out int n); void GetAt(int i, out PropertyKey k); void GetValue(ref PropertyKey k, out PropVariant v); }
    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(nint a, nint b, nint c, out nint d); void GetParent(out nint p);
        void GetDisplayName(int kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }
    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemArray
    {
        void BindToHandler(); void GetPropertyStore(); void GetPropertyDescriptionList(); void GetAttributes();
        void GetCount(out int count); void GetItemAt(int index, out IShellItem item);
    }
    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory { void GetImage(POINT size, int flags, out nint bitmap); }

    [DllImport("shell32", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, nint ctx, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object item);
    [DllImport("shell32")] static extern int SHCreateShellItemArrayFromDataObject(System.Runtime.InteropServices.ComTypes.IDataObject data, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, out IShellItemArray items);
    [DllImport("shell32")] static extern int SHGetPropertyStoreForWindow(nint h, ref Guid iid, out IPropertyStore store);
    [DllImport("shell32")] static extern nint SHAppBarMessage(int message, ref APPBARDATA data);
    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string? root, ref RECYCLEINFO info);
    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(nint owner, string? root, int flags);
    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref FILEOPERATION operation);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint FindWindowEx(nint parent, nint after, string cls, string? title);
    [DllImport("imm32")] static extern nint ImmGetDefaultIMEWnd(nint h);
    [DllImport("user32")] static extern nint GetKeyboardLayout(int thread);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool SendNotifyMessage(nint h, int message, nint w, string l);
    [DllImport("user32")] static extern nint SendMessageTimeout(nint h, int message, nint w, nint l, int flags, int timeout, out nint result);
    [DllImport("user32")] static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int height, int flags);
    [DllImport("ole32")] static extern int PropVariantClear(ref PropVariant v);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(nint h, int attribute, out int value, int size);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(nint h, int attribute, out RECT value, int size);
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(nint h, int attribute, ref int value, int size);
    [DllImport("dwmapi")] static extern int DwmRegisterThumbnail(nint target, nint source, out nint id);
    [DllImport("dwmapi")] static extern int DwmUnregisterThumbnail(nint id);
    [DllImport("dwmapi")] static extern int DwmQueryThumbnailSourceSize(nint id, out POINT size);
    [DllImport("dwmapi")] static extern int DwmUpdateThumbnailProperties(nint id, ref THUMBNAIL properties);
    [DllImport("gdi32")] static extern bool DeleteObject(nint o);
    [DllImport("kernel32")] static extern nint OpenProcess(int access, bool inherit, int pid);
    [DllImport("user32")] static extern bool SetLayeredWindowAttributes(nint h, int key, byte alpha, int flags);
    [DllImport("kernel32")] static extern bool CloseHandle(nint h);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(nint p, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern int GetApplicationUserModelId(nint p, ref int size, StringBuilder id);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc callback, nint param);
    [DllImport("user32")] static extern bool IsWindowVisible(nint h);
    [DllImport("user32")] public static extern bool IsIconic(nint h);
    [DllImport("user32")] public static extern bool IsZoomed(nint h);
    [DllImport("user32")] public static extern bool LockWorkStation();
    [DllImport("powrprof")] public static extern bool SetSuspendState(bool hibernate, bool force, bool disableWake);
    [DllImport("kernel32")] static extern bool GetSystemPowerStatus([Out] byte[] status);
    [DllImport("user32")] static extern void keybd_event(byte key, byte scan, int flags, nint extra);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint h, StringBuilder text, int max);
    [DllImport("user32")] static extern int GetWindowTextLength(nint h);
    [DllImport("user32")] static extern nint GetWindow(nint h, int command);
    [DllImport("user32")] static extern int GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32")] static extern nint GetWindowLongPtr(nint h, int index);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string name);
    [DllImport("user32")] static extern bool RegisterShellHookWindow(nint hwnd);
    [DllImport("user32")] static extern nint SetWindowLongPtr(nint h, int index, nint value);
    [DllImport("user32")] static extern bool GetWindowRect(nint h, out RECT r);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(nint h, StringBuilder name, int max);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint FindWindow(string cls, string? title);
    [DllImport("user32")] public static extern nint GetForegroundWindow();
    [DllImport("user32")] public static extern bool SetForegroundWindow(nint h);
    [DllImport("user32")] static extern bool ShowWindowAsync(nint h, int command);
    [DllImport("user32")] static extern bool PostMessage(nint h, int message, nint w, nint l);
    [DllImport("user32")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32")] static extern nint MonitorFromPoint(POINT p, int flags);
    [DllImport("user32")] static extern nint MonitorFromWindow(nint hwnd, int flags);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(nint m, ref MONITORINFO info);
    [DllImport("user32")] static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorProc proc, nint data);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevices(string device, int index, ref DISPLAYDEVICE info, int flags);
    [DllImport("shcore")] static extern int GetDpiForMonitor(nint monitor, int type, out int x, out int y);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool SystemParametersInfo(int action, int param, StringBuilder value, int flags);
}
