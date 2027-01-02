using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace MiniDock;

/// <summary>把設定存成一個檔案帶到別台電腦。匯入前先備份目前的設定，匯錯了可以換回來。</summary>
static class Backup
{
    const string Mark = "%USERPROFILE%";
    static readonly string Previous = Path.Combine(Settings.Folder, "settings-before-import.json");
    static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>個人資料夾在每台電腦的名稱可能不同，所以換成代號。</summary>
    public static string Pack(Settings settings, string profile) =>
        JsonSerializer.Serialize(settings).Replace(Escape(profile), Escape(Mark), StringComparison.OrdinalIgnoreCase);

    /// <summary>不是 MiniDock 的設定檔時丟出例外。</summary>
    public static Settings Unpack(string text, string profile)
    {
        var settings = JsonSerializer.Deserialize<Settings>(text.Replace(Escape(Mark), Escape(profile)));
        if (settings == null || typeof(Settings).GetProperties().Any(p => p.GetValue(settings) == null)) throw new InvalidDataException();
        return settings;
    }

    /// <summary>JSON 裡的寫法；加上結尾的反斜線，才不會認錯名稱開頭相同的資料夾。</summary>
    static string Escape(string folder) => JsonSerializer.Serialize(folder + "\\").Trim('"');

    public static void Show(Settings settings)
    {
        var panel = new StackPanel { Margin = new(18) };
        panel.Children.Add(new TextBlock
        {
            Text = "備份包含釘選、桌面格子、便利貼、行程和外觀，不包含檔案和程式。便利貼的內容沒有加密，請自己保管好備份檔。",
            TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new(0, 0, 0, 14),
        });
        var window = new Window
        {
            Title = "備份與還原", Width = 360, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, FontFamily = Look.Font, Content = panel,
        };
        void Add(string name, Action action)
        {
            var button = new Button { Content = name, Padding = new(14, 8, 14, 8), Margin = new(0, 0, 0, 8) };
            button.Click += (_, _) => { window.Close(); action(); };
            panel.Children.Add(button);
        }
        Add("匯出設定⋯", () => Export(settings));
        Add("匯入設定⋯", () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "選擇 MiniDock 備份檔", Filter = "MiniDock 備份|*.json" };
            if (dialog.ShowDialog() == true) Import(dialog.FileName, settings);
        });
        if (File.Exists(Previous)) Add($"換回匯入前的設定（{File.GetLastWriteTime(Previous):M/d HH:mm}）", () => Import(Previous, settings));
        window.Loaded += (_, _) => window.Activate();
        window.Show();
    }

    static void Export(Settings settings)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Title = "匯出設定", FileName = $"MiniDock 備份 {DateTime.Now:yyyy-MM-dd}", DefaultExt = ".json", Filter = "MiniDock 備份|*.json" };
        if (dialog.ShowDialog() != true) return;
        try { File.WriteAllText(dialog.FileName, Pack(settings, Profile)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Tell("沒有存成功：" + e.Message); }
    }

    static void Import(string path, Settings current)
    {
        try
        {
            var next = Unpack(File.ReadAllText(path), Profile);
            if (MessageBox.Show($"要換成這份設定嗎？\n\n{next.Pins!.Count} 個釘選、{next.Boxes.Count} 個桌面格子\n\nMiniDock 會重新啟動。目前的設定會先備份，可以再換回來。", "備份與還原", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            // 這幾項屬於這台電腦，不跟著備份走
            (next.Screen, next.AskedVersion) = (current.Screen, current.AskedVersion);
            next.TaskbarWasAutoHide = current.HideTaskbar ? current.TaskbarWasAutoHide : Shell.TaskbarAutoHide;
            File.WriteAllText(Previous, JsonSerializer.Serialize(current));
            next.Save();
            Settings.Locked = true; // 關閉途中不要把舊設定存回去
            Shell.Launch(Environment.ProcessPath!, "--updated");
            Application.Current.Shutdown();
        }
        catch (Exception e) when (e is JsonException or InvalidDataException) { Tell("這不是 MiniDock 的備份檔，目前的設定沒有改變。"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Tell("沒有匯入，目前的設定沒有改變：" + e.Message); }
    }

    static void Tell(string text) => MessageBox.Show(text, "備份與還原");
}
