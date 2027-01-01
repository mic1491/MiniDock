using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;

namespace MiniDock;

/// <summary>從 GitHub Release 更新。只讀取公開的版本資訊；一定先詢問，核對 SHA-256 後才取代程式。</summary>
static class Updater
{
    public const string Page = "https://github.com/mic1491/MiniDock";
    const string Api = "https://api.github.com/repos/mic1491/MiniDock/releases?per_page=5";

    public static readonly int Current = typeof(Updater).Assembly.GetName().Version!.Major;
    static DateTime next = DateTime.UtcNow.AddMinutes(1); // 開機時先讓其他程式啟動
    static bool busy;

    public static void About() => MessageBox.Show($"MiniDock v{Current}\n\n開發者：Matt @ IT 診療室\n{Page}", "關於 MiniDock");

    /// <summary>每天檢查一次；同一個新版只主動詢問一次。</summary>
    public static void Daily(Settings settings)
    {
        if (!settings.AutoUpdate || DateTime.UtcNow < next) return;
        next = DateTime.UtcNow.AddDays(1);
        Check(settings, false);
    }

    public static async void Check(Settings settings, bool asked)
    {
        if (busy) return;
        busy = true;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("MiniDock");
            using var json = JsonDocument.Parse(await http.GetStringAsync(Api));
            int Number(JsonElement r) => r.GetProperty("tag_name").GetString() is ['v', .. var n] && int.TryParse(n, out int v) ? v : 0;
            var release = json.RootElement.EnumerateArray().MaxBy(Number);
            int version = release.ValueKind == JsonValueKind.Object ? Number(release) : 0;
            if (version <= Current) { if (asked) Tell($"目前的 v{Current} 已經是最新版。"); return; }
            if (!asked && settings.AskedVersion == version) return;
            settings.AskedVersion = version;
            settings.Save();
            if (MessageBox.Show($"MiniDock v{version} 已經發佈，目前是 v{Current}。\n要現在下載並更新嗎？更新後會自動重新啟動，釘選和設定都會保留。", "MiniDock 更新", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            // 完整版約 150 MB，small 版約 26 MB：更新成同一種
            string exe = Environment.ProcessPath!, kind = new FileInfo(exe).Length > 80_000_000 ? "windows-x64" : "small";
            var asset = release.GetProperty("assets").EnumerateArray().First(a => a.GetProperty("name").GetString()!.Contains(kind));
            var zip = await http.GetByteArrayAsync(asset.GetProperty("browser_download_url").GetString());
            if (asset.GetProperty("digest").GetString() != "sha256:" + Convert.ToHexStringLower(SHA256.HashData(zip))) throw new InvalidDataException("下載的檔案不完整");
            await Task.Run(() => Replace(exe, zip));
            zip = null;
            Shell.Launch(exe, "--updated");
            Application.Current.Shutdown();
        }
        catch (Exception e)
        {
            if (asked || settings.AskedVersion > Current) Tell($"更新沒有完成，目前的版本不受影響。\n{e.Message}\n\n也可以到 {Page}/releases 手動下載。");
        }
        finally { busy = false; }
    }

    /// <summary>執行中的 exe 不能覆寫，但可以改名；任何一步失敗都換回原本的。</summary>
    static void Replace(string exe, byte[] zip)
    {
        using (var archive = new ZipArchive(new MemoryStream(zip)))
            archive.GetEntry("MiniDock.exe")!.ExtractToFile(exe + ".new", true);
        File.Move(exe, exe + ".old", true);
        try { File.Move(exe + ".new", exe); }
        catch { File.Move(exe + ".old", exe, true); throw; }
    }

    /// <summary>更新後的第一次啟動：清掉舊檔。還被佔用就留到下次。</summary>
    public static void CleanUp()
    {
        try { File.Delete(Environment.ProcessPath + ".old"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static void Tell(string text) => MessageBox.Show(text, "MiniDock 更新");
}
