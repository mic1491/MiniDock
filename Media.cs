using System.IO;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MiniDock;

/// <summary>Dock 上的照片與影片。縮圖由 Windows 產生並快取，所以不必載入原始大圖。</summary>
static class Media
{
    const string Photos = ".jpg .jpeg .png .gif .bmp .webp .heic .tif .tiff", Videos = ".mp4 .m4v .mov .wmv .avi .mkv";

    static bool Is(string path, string types) => types.Split(' ').Contains(Path.GetExtension(path).ToLowerInvariant());
    public static bool IsPhoto(string path) => Is(path, Photos);
    public static bool IsVideo(string path) => Is(path, Videos);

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

    public const string Programs = "程式與捷徑", Other = "其他", Places = "系統";
    static readonly (string Name, string Types)[] Kinds =
    [
        ("圖片", Photos + " .svg .psd .ai"), ("影片", Videos + " .webm"), ("音樂", ".mp3 .m4a .wav .flac .aac .ogg"),
        ("文件", ".pdf .doc .docx .xls .xlsx .csv .ppt .pptx .odt .ods .odp .txt .md .rtf"), ("壓縮檔", ".zip .7z .rar .tar .gz .iso"),
        (Programs, ".exe .lnk .url .msi .bat .cmd .ps1 .appref-ms"), (Other, ""), ("資料夾", ""),
    ];

    static int Kind(FileSystemInfo f) => f is DirectoryInfo ? Kinds.Length - 1 : Array.FindIndex(Kinds, k => Is(f.Name, k.Types)) is var i and >= 0 ? i : Kinds.Length - 2;
    public static string KindOf(FileSystemInfo f) => Kinds[Kind(f)].Name;

    /// <summary>桌面上的項目（包括「桌面整理」裡的）依類型分組，同組內最近修改的在前。只讀取，不搬動任何檔案。</summary>
    public static List<(string Id, string Name, string Group)> DesktopStacks(int most = 300)
    {
        var files = new List<FileSystemInfo>();
        var places = new List<string> { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) }; // 自己的與所有使用者共用的桌面
        try { places.AddRange(Directory.GetDirectories(Tidy.Folder)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        foreach (var place in places)
            try { files.AddRange(Visible(place)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return [.. SystemPlaces(), .. files.OrderBy(Kind).ThenByDescending(f => f.LastWriteTimeUtc).Take(most)
            .Select(f => (f.FullName, Label(f), KindOf(f)))];
    }

    /// <summary>本機、網路這些不是檔案，讀桌面資料夾時看不到，所以另外列出。</summary>
    static IEnumerable<(string, string, string)> SystemPlaces()
    {
        yield return (Shell.Computer, "本機", Places);
        yield return ("shell:Personal", "文件", Places);
        yield return ("shell:NetworkPlacesFolder", "網路", Places);
        yield return (Shell.ControlPanel, "控制台", Places);
        using var hidden = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel");
        if (hidden?.GetValue("{59031a47-3f72-44a7-89c5-5595fe6b30ee}") is 0) yield return ("shell:Profile", Environment.UserName, Places);
    }

    static string Label(FileSystemInfo f) => f.Extension.ToLowerInvariant() is ".lnk" or ".url" ? Path.GetFileNameWithoutExtension(f.Name) : f.Name;

    /// <summary>資料夾裡的所有項目，最近修改的在前。</summary>
    public static List<(string Id, string Name)> Listing(string folder)
    {
        try { return [.. Visible(folder).OrderByDescending(f => f.LastWriteTimeUtc).Select(f => (f.FullName, Label(f)))]; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    public static IEnumerable<FileSystemInfo> Visible(string folder) =>
        new DirectoryInfo(folder).EnumerateFileSystemInfos().Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0);

    /// <summary>資料夾裡最近修改的項目；第一個是資料夾本身。</summary>
    public static List<(string Id, string Name)> Recent(string folder)
    {
        var list = new List<(string, string)> { (folder, "開啟資料夾") };
        try
        {
            list.AddRange(Visible(folder).OrderByDescending(f => f.LastWriteTimeUtc).Take(40).Select(f => (f.FullName, f.Name)));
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
