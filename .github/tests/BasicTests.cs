using System.IO;
using System.Reflection;
using System.Text.Json;

namespace MiniDock;

static class BasicTests
{
    [STAThread]
    static int Main()
    {
        (string Name, Action Test)[] tests =
        [
            ("Media extensions and desktop groups", MediaGroups),
            ("Slideshow order and wraparound", SlideshowOrder),
            ("Slideshow missing and empty folder", EmptySlideshow),
            ("Folder listing filters and sorts files", FolderListing),
            ("Recent file list has a 40-file limit", RecentLimit),
            ("Desktop tidy reserves unused names", TidyNames),
            ("Desktop tidy moves a file and refuses to overwrite", TidyMove),
            ("Settings preserve pins and Unicode text", SettingsRoundTrip),
            ("Backup moves user folders and rejects other files", BackupRoundTrip),
            ("Older settings retain defaults for omitted fields", SettingsDefaults),
        ];

        int failed = 0;
        foreach (var (name, test) in tests)
        {
            try
            {
                test();
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception ex)
            {
                failed++;
                Console.Error.WriteLine($"FAIL {name}: {ex}");
            }
        }

        Console.WriteLine($"{tests.Length - failed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    static void MediaGroups()
    {
        Equal(true, Media.IsPhoto("PHOTO.JPG"));
        Equal(false, Media.IsPhoto("photo.jpg.tmp"));
        Equal(true, Media.IsVideo("CLIP.MKV"));
        Equal(false, Media.IsVideo("clip"));
        Equal("文件", Media.KindOf(new FileInfo("REPORT.PDF")));
        Equal(Media.Programs, Media.KindOf(new FileInfo("App.LNK")));
        Equal(Media.Other, Media.KindOf(new FileInfo("README")));
        Equal("資料夾", Media.KindOf(new DirectoryInfo("folder.jpg")));
    }

    static void BackupRoundTrip()
    {
        var settings = new Settings { Pins = [@"C:\Users\matt\Desktop\報告.pdf", @"C:\Users\matthew\a.exe", "minidock:apps"] };
        settings.Boxes.Add(new Box { Id = "note", Text = "買牛奶\n\"引號\"" });
        var text = Backup.Pack(settings, @"C:\Users\Matt");
        Equal(false, text.Contains(@"Users\\matt\\", StringComparison.OrdinalIgnoreCase));
        var loaded = Backup.Unpack(text, @"D:\使用者\波比");
        Equal(@"D:\使用者\波比\Desktop\報告.pdf", loaded.Pins![0]);
        Equal(@"C:\Users\matthew\a.exe", loaded.Pins[1]);
        Equal("買牛奶\n\"引號\"", loaded.Boxes[0].Text);
        foreach (var bad in new[] { "", "{}", "[]", "null", "hello", "{\"Pins\":[],\"Boxes\":null}" })
        {
            bool rejected = false;
            try { Backup.Unpack(bad, @"C:\Users\Matt"); }
            catch (Exception e) when (e is JsonException or InvalidDataException) { rejected = true; }
            Equal(true, rejected);
        }
    }

    static void SlideshowOrder() => InTempFolder(folder =>
    {
        var last = Write(folder, "b.PNG");
        var first = Write(folder, "A.jpg");
        Write(folder, "0.mp4");
        Equal(first, Media.NextPhoto(folder, null));
        Equal(last, Media.NextPhoto(folder, first));
        Equal(first, Media.NextPhoto(folder, last));
        File.Delete(first);
        Equal(last, Media.NextPhoto(folder, first));
    });

    static void EmptySlideshow() => InTempFolder(folder =>
    {
        Equal<string?>(null, Media.NextPhoto(folder, null));
        Write(folder, "notes.txt");
        Equal<string?>(null, Media.NextPhoto(folder, null));
        Equal<string?>(null, Media.NextPhoto(Path.Combine(folder, "missing"), null));
    });

    static void FolderListing() => InTempFolder(folder =>
    {
        var older = Write(folder, "old.txt");
        var shortcut = Write(folder, "App.LNK");
        var hidden = Write(folder, "hidden.txt");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        File.SetLastWriteTimeUtc(older, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(shortcut, new DateTime(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        var entries = Media.Listing(folder);
        Equal(2, entries.Count);
        Equal((shortcut, "App"), entries[0]);
        Equal((older, "old.txt"), entries[1]);
        Equal(0, Media.Listing(Path.Combine(folder, "missing")).Count);
    });

    static void RecentLimit() => InTempFolder(folder =>
    {
        for (int i = 0; i < 41; i++)
            Write(folder, $"{i}.txt");
        var entries = Media.Recent(folder);
        Equal(41, entries.Count);
        Equal((folder, "開啟資料夾"), entries[0]);
        Equal(40, entries.Skip(1).Select(entry => entry.Id).Distinct().Count());
    });

    // Exercise the production move and collision logic with temporary files.
    static void TidyNames() => InTempFolder(folder =>
    {
        var path = Write(folder, "report.txt");
        Write(folder, "report (2).txt");
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Equal(Path.Combine(folder, "report (3).txt"), TidyHelper<string>("Free", path, reserved));
        Equal(Path.Combine(folder, "report (4).txt"), TidyHelper<string>("Free", path, reserved));
    });

    static void TidyMove() => InTempFolder(folder =>
    {
        var source = Write(folder, "report.txt", "source");
        var destination = Path.Combine(folder, "sorted", "report.txt");
        Equal(true, TidyHelper<bool>("TryMove", source, destination));
        Equal(false, File.Exists(source));
        Equal("source", File.ReadAllText(destination));

        Write(folder, "report.txt", "new file");
        Equal(false, TidyHelper<bool>("TryMove", source, destination));
        Equal("new file", File.ReadAllText(source));
        Equal("source", File.ReadAllText(destination));
    });

    static void SettingsRoundTrip()
    {
        var original = new Settings { Pins = ["文件.lnk"], City = "臺北", DockSize = 74, ReserveSpace = false };
        var restored = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(original))!;
        Equal("文件.lnk", restored.Pins!.Single());
        Equal("臺北", restored.City);
        Equal(74d, restored.DockSize);
        Equal(false, restored.ReserveSpace);
    }

    static void SettingsDefaults()
    {
        var settings = JsonSerializer.Deserialize<Settings>("""{"DockSize":48}""")!;
        Equal(48d, settings.DockSize);
        Equal<List<string>?>(null, settings.Pins);
        Equal(0, settings.Slideshows.Count);
        Equal(true, settings.ReserveSpace);
    }

    static T TidyHelper<T>(string name, params object[] args) =>
        (T)typeof(Tidy).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args)!;

    static void InTempFolder(Action<string> test)
    {
        var folder = Directory.CreateTempSubdirectory("minidock-tests-");
        try { test(folder.FullName); }
        finally { folder.Delete(recursive: true); }
    }

    static string Write(string folder, string name, string contents = "")
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, contents);
        return path;
    }

    static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {(object?)expected ?? "<null>"}, got {(object?)actual ?? "<null>"}");
    }
}
