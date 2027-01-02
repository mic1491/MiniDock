using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace MiniDock;

/// <summary>使用者設定，存於 %AppData%\MiniDock\settings.json</summary>
class Settings
{
    public List<string>? Pins { get; set; }              // null = 第一次執行
    public List<string> Slideshows { get; set; } = [];   // 正在輪播照片的資料夾
    public string City { get; set; } = "";               // 天氣小工具的城市
    public bool AppsPinned { get; set; }                 // 是否已加入「應用程式」圖示（只加一次，移除後不再出現）
    public bool DesktopPinned { get; set; }              // 同上，「桌面疊放」
    public bool ClockPinned { get; set; }                // 同上，「日曆」與「時鐘」
    public bool SystemPinned { get; set; }               // 同上，「本機」「控制台」「設定」
    public double DockSize { get; set; } = 54;           // 圖示大小，36～88
    public double Transparency { get; set; }             // 底板透明度，0 = 毛玻璃，1 = 只剩圖示
    public bool ReserveSpace { get; set; } = true;       // 保留 Dock 的空間；關閉則被視窗蓋到時自動隱藏
    public string LauncherKey { get; set; } = "Alt+Space"; // 叫出啟動台的快速鍵，空字串 = 停用
    public bool PickWindow { get; set; }                 // 點有多個視窗的圖示時，先列出視窗
    public bool ReduceMotion { get; set; }               // 不放大、不彈跳、沒有動畫
    public string WinOptSuite { get; set; } = "";        // WinOptSuite.exe 的位置
    public string Screen { get; set; } = "";             // Dock 所在螢幕，空字串 = 跟隨主要螢幕
    public string BoxScreen { get; set; } = "";          // 目前的格子位置屬於哪種螢幕大小
    public Dictionary<string, Dictionary<string, double[]>> BoxPlaces { get; set; } = []; // 其他螢幕大小的格子位置
    public bool MenuBar { get; set; } = true;            // 頂部選單列
    public List<string> HiddenItems { get; set; } = [];  // 選單列右側隱藏的項目
    public bool BoxesOn { get; set; }                    // 桌面格子
    public bool BoxesHideIcons { get; set; } = true;     // 有格子時隱藏原本的桌面圖示
    public double BoxTransparency { get; set; }          // 格子底色透明度，0～1
    public List<Box> Boxes { get; set; } = [];
    public List<string> BoxKinds { get; set; } = [];     // 已經建立過格子的類型；使用者移除後不再自動加回
    public bool AutoUpdate { get; set; } = true;         // 每天檢查一次新版
    public int AskedVersion { get; set; }                // 已經詢問過的新版
    public bool HideTaskbar { get; set; }
    public bool TaskbarWasAutoHide { get; set; }         // 還原工作列時用

    public static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MiniDock");
    static readonly string FilePath = Path.Combine(Folder, "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public static bool Locked; // 已經匯入新設定，等待重新啟動

    public void Save()
    {
        if (Locked) return;
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this));
            File.Move(FilePath + ".tmp", FilePath, true); // 先寫暫存檔再取代，斷電也不會壞檔
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        using var mutex = new Mutex(true, "MiniDock.SingleInstance", out bool first);
        if (!first)
        {
            if (!args.Contains("--updated")) return;
            try { if (!mutex.WaitOne(20_000)) return; } // 等舊版結束
            catch (AbandonedMutexException) { }         // 舊版已經結束
        }
        Updater.CleanUp();

        // 軟體繪製：不載入顯示卡驅動，記憶體少很多，也不受驅動問題影響
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        var settings = Settings.Load();
        try { new Application().Run(new DockWindow(settings)); }
        catch (Exception e)
        {
            Directory.CreateDirectory(Settings.Folder);
            File.WriteAllText(Path.Combine(Settings.Folder, "crash.log"), $"{DateTime.Now}\n{e}");
        }
        finally { if (settings.HideTaskbar) Shell.ShowTaskbar(settings.TaskbarWasAutoHide); }
    }
}
