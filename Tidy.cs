using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace MiniDock;

/// <summary>一鍵整理桌面：先列清單、確認後才搬；只在桌面內改位置，不覆蓋、不刪除，可以復原上一次。</summary>
static class Tidy
{
    public record Move(string From, string To);

    static readonly string LogPath = Path.Combine(Settings.Folder, "tidy.json");
    static string Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    public static string Folder => Path.Combine(Desktop, "桌面整理");
    public static bool CanUndo => File.Exists(LogPath);

    /// <summary>捷徑、程式、資料夾、下載到一半的檔案，以及釘在 Dock 上的檔案都留在原位。</summary>
    public static List<Move> Plan(IEnumerable<string> pinned)
    {
        var keep = pinned.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var moves = new List<Move>();
        foreach (var file in Media.Visible(Desktop).OfType<FileInfo>().OrderBy(f => f.Name))
            if (Media.KindOf(file) is var kind && kind != Media.Programs && !keep.Contains(file.FullName) && file.Extension.ToLowerInvariant() is not (".crdownload" or ".part" or ".partial" or ".download" or ".opdownload" or ".tmp"))
                moves.Add(new(file.FullName, Free(Path.Combine(Folder, kind, file.Name), taken)));
        return moves;
    }

    /// <summary>同名時加上 (2)、(3)⋯，絕不覆蓋。</summary>
    static string Free(string path, HashSet<string>? taken = null)
    {
        var result = path;
        for (int i = 2; Path.Exists(result) || taken?.Contains(result) == true; i++)
            result = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)} ({i}){Path.GetExtension(path)}");
        taken?.Add(result);
        return result;
    }

    /// <summary>傳回沒有搬成的檔名（例如正在使用中）。</summary>
    public static List<string> Run(List<Move> moves)
    {
        Save(moves); // 先寫復原紀錄再搬，中途當機也能復原
        var failed = moves.Where(m => !TryMove(m.From, m.To)).ToList();
        Save(moves.Except(failed).ToList());
        return [.. failed.Select(m => Path.GetFileName(m.From))];
    }

    public static List<string> Undo()
    {
        var moves = JsonSerializer.Deserialize<List<Move>>(File.ReadAllText(LogPath)) ?? [];
        var failed = moves.Where(m => File.Exists(m.To) && !TryMove(m.To, Free(m.From))).ToList(); // 之後被搬走或刪掉的就略過
        foreach (var folder in moves.Select(m => Path.GetDirectoryName(m.To)!).Distinct().Append(Folder))
            try { Directory.Delete(folder); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // 只刪得掉空資料夾
        Save(failed);
        return [.. failed.Select(m => Path.GetFileName(m.To))];
    }

    static bool TryMove(string from, string to)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(from, to);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static void Save(List<Move> moves)
    {
        Directory.CreateDirectory(Settings.Folder);
        if (moves.Count == 0) File.Delete(LogPath);
        else File.WriteAllText(LogPath, JsonSerializer.Serialize(moves));
    }

    // ───── 畫面 ─────

    public static void Start(IEnumerable<string> pinned) => Guard(() =>
    {
        var moves = Plan(pinned);
        if (moves.Count == 0) { Tell("桌面上沒有需要整理的檔案。"); return; }
        var list = string.Join("\n\n", moves.GroupBy(m => Path.GetFileName(Path.GetDirectoryName(m.To)!))
            .Select(g => $"{g.Key}（{g.Count()}）\n" + string.Join("\n", g.Select(m => "    " + Path.GetFileName(m.From) + (Path.GetFileName(m.From) == Path.GetFileName(m.To) ? "" : "  →  " + Path.GetFileName(m.To))))));
        if (Confirm($"把 {moves.Count} 個檔案搬到桌面的「桌面整理」資料夾？", list)) Report("整理", Run(moves));
    });

    public static void StartUndo() => Guard(() => Report("復原", Undo()));

    static void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { Tell("沒有完成：" + e.Message); }
    }

    static void Report(string what, List<string> failed)
    {
        if (failed.Count > 0) Tell($"已{what}，但有 {failed.Count} 個檔案沒有搬動，可能正在使用中：\n\n" + string.Join("\n", failed.Take(15)));
    }

    static void Tell(string text) => MessageBox.Show(text, "MiniDock 桌面整理");

    static bool Confirm(string question, string list)
    {
        Button Choice(string text, bool yes) => new() { Content = text, IsCancel = !yes, Padding = new(20, 6, 20, 6), Margin = new(8, 0, 0, 0) };
        var (ok, cancel) = (Choice("開始整理", true), Choice("取消", false));
        var window = new Window
        {
            Title = "MiniDock 桌面整理", Width = 460, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, FontFamily = Look.Font, FontSize = 13,
            Content = new StackPanel
            {
                Margin = new(16),
                Children =
                {
                    new TextBlock { Text = question, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = "捷徑、程式、資料夾和釘在 Dock 上的檔案會留在原位。之後可以在同一個選單復原。", TextWrapping = TextWrapping.Wrap, Opacity = 0.65, Margin = new(0, 6, 0, 12) },
                    new TextBox { Text = list, IsReadOnly = true, Height = 280, Padding = new(8), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto },
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0), Children = { cancel, ok } },
                },
            },
        };
        ok.Click += (_, _) => window.DialogResult = true;
        window.Loaded += (_, _) => window.Activate();
        return window.ShowDialog() == true;
    }
}
