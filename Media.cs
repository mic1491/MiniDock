using System.IO;
using System.Windows.Threading;

namespace MiniDock;

/// <summary>Dock 上的照片與影片。縮圖由 Windows 產生並快取，所以不必載入原始大圖。</summary>
static class Media
{
    static bool Is(string path, string types) => types.Split(' ').Contains(Path.GetExtension(path).ToLowerInvariant());
    public static bool IsPhoto(string path) => Is(path, ".jpg .jpeg .png .gif .bmp .webp .heic .tif .tiff");
    public static bool IsVideo(string path) => Is(path, ".mp4 .m4v .mov .wmv .avi .mkv");

    /// <summary>資料夾中 current 的下一張（依檔名循環）；沒有照片或讀不到則為 null。</summary>
    public static string? NextPhoto(string folder, string? current)
    {
        try
        {
            if (!Directory.Exists(folder)) return null;
            string? first = null, next = null;
            foreach (var file in Directory.EnumerateFiles(folder).Where(IsPhoto))
            {
                if (first == null || Compare(file, first) < 0) first = file;
                if (current != null && Compare(file, current) > 0 && (next == null || Compare(file, next) < 0)) next = file;
            }
            return next ?? first;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>資料夾裡最近修改的項目；第一個是資料夾本身。</summary>
    public static List<(string Id, string Name)> Recent(string folder)
    {
        var list = new List<(string, string)> { (folder, "開啟資料夾") };
        try
        {
            list.AddRange(new DirectoryInfo(folder).EnumerateFileSystemInfos().Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                .OrderByDescending(f => f.LastWriteTimeUtc).Take(40).Select(f => (f.FullName, f.Name)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return list;
    }

    static int Compare(string a, string b) => StringComparer.OrdinalIgnoreCase.Compare(a, b);

    /// <summary>在背景執行緒工作，避免慢速磁碟卡住動畫。</summary>
    public static void Background(Action work)
    {
        var thread = new Thread(() =>
        {
            try { work(); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); } // 釋放這個執行緒的繪圖資源
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }
}
