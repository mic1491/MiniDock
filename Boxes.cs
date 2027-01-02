using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MiniDock;

/// <summary>一個格子的設定。Id 是檔案類型（例如「圖片」）、資料夾路徑或小工具（widget:）；位置以主螢幕左上角為準。</summary>
class Box
{
    public string Id { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = Boxes.Cell * 4 + Boxes.Pad;
    public double Height { get; set; } = Boxes.Head + Boxes.Cell;
    public bool Folded { get; set; }
    public string Text { get; set; } = ""; // 行程、便利貼的內容
}

/// <summary>桌面格子：貼在桌面上的分類視窗。類型格子只是分組顯示桌面檔案，不搬動；資料夾格子直接顯示該資料夾。</summary>
class Boxes
{
    public const double Cell = 88, Pad = 20, Head = 46;
    const int Most = 200; // 一個格子最多顯示幾個，避免佔用太多記憶體

    readonly Settings settings;
    readonly nint dock;
    readonly List<BoxWindow> windows = [];
    BitmapSource? glass;
    bool dark, busy, lifted;
    volatile bool closed;
    public double Dpi { get; private set; } = 1;

    public Rect Screen { get; private set; }
    public static string Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    public Boxes(Settings settings, nint dock, BitmapSource? glass, bool dark, Rect screen, double dpi)
    {
        (this.settings, this.dock) = (settings, dock);
        (this.glass, this.dark, Screen, Dpi) = (glass, dark, screen, dpi);
        Adapt();
        AddKinds(Media.DesktopStacks(int.MaxValue).CountBy(f => f.Group));
        foreach (var box in settings.Boxes) if (box.Id != Drives.Group) Open(box); // 外接裝置等真的有插入才顯示
        Drives.Changed();
        if (settings.BoxesHideIcons && Shell.DesktopIcons) Shell.ToggleDesktopIcons();
        Refresh();
    }

    /// <summary>第一次出現的類型各加一格。「其他」一定要有：沒有專屬格子的檔案都放這裡，不會有檔案看不到。</summary>
    List<Box> AddKinds(IEnumerable<KeyValuePair<string, int>> kinds)
    {
        var added = new List<Box>();
        foreach (var (kind, count) in kinds.Append(new(Media.Other, 0)))
        {
            bool known = settings.BoxKinds.Contains(kind);
            if (!known) settings.BoxKinds.Add(kind);
            if (known && kind != Media.Other || settings.Boxes.Any(b => b.Id == kind)) continue;
            var box = new Box { Id = kind, Height = Head + Cell * (count > 4 ? 2 : 1) };
            FindSpace(box);
            settings.Boxes.Add(box);
            added.Add(box);
        }
        settings.Save();
        return added;
    }

    /// <summary>拖動時吸附：靠近螢幕邊緣或附近的格子就對齊，相鄰時保持固定間距。</summary>
    public (double X, double Y) Snap(BoxWindow moving, Rect r)
    {
        const double Gap = 14, Near = 12;
        List<double> xs = [Screen.X + 16, Screen.Right - 16 - r.Width], ys = [Screen.Y + 48];
        foreach (var o in windows.Where(w => w != moving).Select(w => new Rect(w.Left, w.Top, w.Width, w.Height)))
        {
            bool beside = r.Top < o.Bottom + Gap + Near && o.Top < r.Bottom + Gap + Near, stacked = r.Left < o.Right + Gap + Near && o.Left < r.Right + Gap + Near;
            if (!beside || !stacked) continue; // 只看緊鄰的格子，不會被遠處的拉走
            xs.AddRange([o.Left, o.Right - r.Width, o.Right + Gap, o.Left - Gap - r.Width]);
            ys.AddRange([o.Top, o.Bottom - r.Height, o.Bottom + Gap, o.Top - Gap - r.Height]);
        }
        static double Closest(double value, List<double> lines) => lines.MinBy(l => Math.Abs(l - value)) is var line && Math.Abs(line - value) <= Near ? line : value;
        return (Closest(r.X, xs), Closest(r.Y, ys));
    }

    /// <summary>從右上角往下找第一個空位，滿了就往左一欄。</summary>
    void FindSpace(Box box, List<Box>? others = null)
    {
        for (double x = Screen.Width - box.Width - 16; x >= 0; x -= box.Width + 16)
            for (double y = 48; y + box.Height <= Screen.Height - 110; y += 2)
                if (!Touches(box, x, y, others ?? settings.Boxes, 14))
                {
                    (box.X, box.Y) = (x, y);
                    return;
                }
        (box.X, box.Y) = (16, 48);
    }

    static bool Touches(Box box, double x, double y, List<Box> others, double gap) =>
        others.Any(b => x < b.X + b.Width + gap && b.X < x + box.Width + gap && y < b.Y + b.Height + gap && b.Y < y + box.Height + gap);

    void Open(Box box)
    {
        var window = new BoxWindow(this, box);
        window.Show();
        Shell.PutOnDesktop(window.Handle);
        window.ApplyLook(glass, dark);
        windows.Add(window);
    }

    public void ApplyLook(BitmapSource? glass, bool dark, Rect screen, double dpi)
    {
        bool rescaled = dpi != Dpi;
        (this.glass, this.dark, Screen, Dpi) = (glass, dark, screen, dpi);
        Adapt();
        foreach (var window in windows)
        {
            window.Reload |= rescaled;
            window.ApplyLook(glass, dark);
        }
    }

    /// <summary>每種螢幕大小各記一份格子位置。第一次用到的大小保持靠左或靠右的距離，放不下或重疊的另外找空位。</summary>
    void Adapt()
    {
        var size = $"{Screen.Width:0}x{Screen.Height:0}";
        if (size == settings.BoxScreen) return;
        if (settings.BoxScreen.Split('x') is [var w, _])
        {
            double width = double.Parse(w);
            settings.BoxPlaces[settings.BoxScreen] = settings.Boxes.ToDictionary(b => b.Id, b => new[] { b.X, b.Y });
            var saved = settings.BoxPlaces.GetValueOrDefault(size);
            var placed = new List<Box>();
            foreach (var b in settings.Boxes)
            {
                if (saved?.GetValueOrDefault(b.Id) is [var x, var y]) (b.X, b.Y) = (x, y);
                else
                {
                    if (b.X + b.Width / 2 > width / 2) b.X += Screen.Width - width;
                    if (b.X < 0 || b.X + b.Width > Screen.Width || b.Y + b.Height > Screen.Height - 110 || Touches(b, b.X, b.Y, placed, 0)) FindSpace(b, placed);
                }
                placed.Add(b);
            }
        }
        settings.BoxScreen = size;
        settings.Save();
    }

    /// <summary>按 Win+D 顯示桌面時，Windows 會把桌面疊到所有視窗上面，這時要把格子提上來；切回程式後放回最底層。</summary>
    public void KeepOnDesktop()
    {
        if (windows.Count == 0 || Shell.ActiveApp() is not (var app, _)) return;
        bool lift = app == 0 && (lifted || Shell.CoveredByDesktop(windows[0].Handle));
        if (lift == lifted) return;
        lifted = lift;
        foreach (var window in windows) Shell.PutOnDesktop(window.Handle, lift ? dock : 0);
    }

    public void KeepBelow(IEnumerable<nint> apps)
    {
        if (lifted) return;
        var set = apps.ToHashSet();
        foreach (var window in windows) if (Shell.IsAboveAny(window.Handle, set)) Shell.PutOnDesktop(window.Handle);
    }

    public double Transparency
    {
        get => settings.BoxTransparency;
        set { settings.BoxTransparency = value; foreach (var window in windows) window.ApplyLook(glass, dark); }
    }

    public void Save() => settings.Save();

    public void OpenMenu(ContextMenu menu)
    {
        Shell.SetForegroundWindow(dock); // 否則點選單外面時不會關閉
        menu.IsOpen = true;
    }

    /// <summary>有外接裝置時才顯示這個格子；全部退出後收起來，但記住位置。使用者移除後不再自動出現。</summary>
    void ShowDrives(List<(string Id, string Name)> drives)
    {
        var window = windows.Find(w => w.Box.Id == Drives.Group);
        if (closed || drives.Count > 0 == (window != null)) return;
        if (window != null) { windows.Remove(window); window.Close(); return; }
        var box = settings.Boxes.Find(b => b.Id == Drives.Group);
        if (box == null)
        {
            if (settings.BoxKinds.Contains(Drives.Group)) return;
            box = new() { Id = Drives.Group, Width = Cell * 2 + Pad };
            FindSpace(box);
            settings.Boxes.Add(box);
            settings.BoxKinds.Add(Drives.Group);
            Save();
        }
        Open(box);
        Refresh();
    }

    public bool DrivesOn
    {
        get => settings.Boxes.Any(b => b.Id == Drives.Group) || !settings.BoxKinds.Contains(Drives.Group);
        set
        {
            ShowDrives([]);
            settings.BoxKinds.Remove(Drives.Group);
            if (!value) { settings.Boxes.RemoveAll(b => b.Id == Drives.Group); settings.BoxKinds.Add(Drives.Group); }
            Save();
            Refresh();
        }
    }

    public void AddFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "選擇要放在桌面上的資料夾" };
        if (dialog.ShowDialog() != true || settings.Boxes.Any(b => b.Id.Equals(dialog.FolderName, StringComparison.OrdinalIgnoreCase))) return;
        var box = new Box { Id = dialog.FolderName, X = 40, Y = 72, Height = Head + Cell * 2 };
        settings.Boxes.Add(box);
        Save();
        Open(box);
        Refresh();
    }

    /// <summary>便利貼可以有很多張，其他小工具各一個；已經有了就不重複加。</summary>
    public BoxWindow AddWidget(string id)
    {
        if (windows.Find(w => w.Box.Id == id) is { } existing) return existing;
        var (_, _, width, height) = DeskWidgets.All.First(w => w.Id == id);
        var box = new Box { Id = id == DeskWidgets.Note ? id + Guid.NewGuid().ToString("N") : id, Width = width, Height = height };
        FindSpace(box);
        settings.Boxes.Add(box);
        Save();
        Open(box);
        return windows[^1];
    }

    public Settings Settings => settings;
    public void AskCity() => Widgets.AskCity(settings);

    public string Plan => settings.Boxes.Find(b => b.Id == DeskWidgets.Plan)?.Text ?? "";

    /// <summary>只移除格子，不動檔案。小工具的文字會一起消失，所以先詢問。</summary>
    public void Remove(BoxWindow window)
    {
        if (window.Box.Text.Trim() != "" && MessageBox.Show("裡面的文字會一起刪除，無法復原。確定要移除嗎？", "MiniDock", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        settings.Boxes.Remove(window.Box);
        windows.Remove(window);
        window.Close();
        Save();
        Refresh();
    }

    public static void Eject(AppEntry drive) => Media.Background(() =>
    {
        if (Drives.Eject(drive.Id) is { } reason) MessageBox.Show($"無法退出「{drive.Name}」。\n\n{reason}", "MiniDock", MessageBoxButton.OK, MessageBoxImage.Warning);
    });

    /// <summary>重新排列：清掉類型格子的位置，資料夾格子與小工具保留。</summary>
    public void Rearrange()
    {
        foreach (var window in windows.Where(w => !w.IsFolder && !w.IsWidget).ToList()) { settings.Boxes.Remove(window.Box); windows.Remove(window); window.Close(); }
        settings.BoxKinds.Clear();
        AddKinds(Media.DesktopStacks(int.MaxValue).CountBy(f => f.Group)).ForEach(Open);
        Refresh();
    }

    /// <summary>在背景讀檔案清單，有變動才更新畫面。前一次還沒讀完就略過，慢速磁碟不會越積越多。</summary>
    public void Refresh()
    {
        foreach (var widget in windows.Where(w => w.IsWidget)) widget.Update();
        if (busy) return;
        busy = true;
        var targets = windows.Where(w => !w.IsWidget).ToList();
        var known = settings.BoxKinds.ToHashSet();
        int size = (int)(48 * Dpi / (1 - 2 * Look.Margin));
        Media.Background(() =>
        {
            try
            {
                var ids = targets.Select(w => w.Box.Id).ToHashSet();
                var items = Media.DesktopStacks(int.MaxValue);
                var drives = Drives.List();
                Application.Current?.Dispatcher.BeginInvoke(() => ShowDrives(drives));
                var kinds = items.CountBy(f => f.Group).ToList();
                if (kinds.Any(k => !known.Contains(k.Key))) Application.Current?.Dispatcher.BeginInvoke(() => { if (!closed) AddKinds(kinds).ForEach(Open); });
                var stacks = items.ToLookup(f => ids.Contains(f.Group) ? f.Group : Media.Other, f => (f.Id, f.Name));
                foreach (var window in targets)
                {
                    if (closed) return;
                    var files = window.Box.Id == Drives.Group ? drives : window.IsFolder ? Media.Listing(window.Box.Id) : [.. stacks[window.Box.Id]];
                    int total = files.Count;
                    if (total > Most) files = [.. files.Take(Most - 1), (window.IsFolder ? window.Box.Id : Desktop, $"還有 {total - Most + 1} 個⋯")];
                    window.Load(files, total, size);
                }
            }
            finally { Application.Current?.Dispatcher.BeginInvoke(() => busy = false); }
        });
    }

    /// <summary>放進格子：類型格子等於放到桌面；同一個磁碟是搬移，不同磁碟是複製，與檔案總管相同。</summary>
    public static void Receive(Box box, bool isFolder, string[] files, bool canMove)
    {
        var folder = isFolder ? box.Id : Desktop;
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        bool Here(string file) => isFolder
            ? folder.Equals(Path.GetDirectoryName(file), StringComparison.OrdinalIgnoreCase) || folder.Equals(file, StringComparison.OrdinalIgnoreCase)
            : new[] { Desktop, common }.Any(d => file.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase));
        foreach (var group in files.Where(f => Path.Exists(f) && !Here(f)).GroupBy(f => canMove && string.Equals(Path.GetPathRoot(f), Path.GetPathRoot(folder), StringComparison.OrdinalIgnoreCase)))
            Shell.Transfer([.. group], folder, group.Key);
    }

    public void Close()
    {
        closed = true;
        Save(); // 剛打的字
        windows.ForEach(w => w.Hide()); // 先全部消失，再逐一關閉
        windows.ForEach(w => w.Close());
        if (settings.BoxesHideIcons && !Shell.DesktopIcons) Shell.ToggleDesktopIcons(); // 格子關掉後要看得到檔案
    }
}

class BoxWindow : Window
{
    readonly Boxes owner;
    readonly Border glassBorder, tint;
    readonly ItemsControl list;
    readonly TextBlock count;
    readonly Dictionary<string, AppEntry> cache = new(StringComparer.OrdinalIgnoreCase); // 只在背景執行緒使用
    List<AppEntry> shown = [];
    BitmapSource? glass;
    bool dark;
    Point press;
    AppEntry? pressed;

    public readonly Box Box;
    public readonly bool IsFolder, IsWidget, IsCard;
    bool IsDrives => Box.Id == Drives.Group;
    readonly ScrollViewer body;
    TextBox? editor;
    DateTime month = DateTime.Today;
    string drawn = "";
    bool unsaved;
    public volatile bool Reload; // 縮放比例改變，重做圖示
    public nint Handle { get; private set; }

    public BoxWindow(Boxes owner, Box box)
    {
        (this.owner, Box, IsFolder, IsWidget) = (owner, box, Path.IsPathRooted(box.Id), box.Id.StartsWith(DeskWidgets.Prefix));
        Title = "MiniDock Box";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        AllowDrop = !IsWidget;
        Background = null;
        ShowInTaskbar = ShowActivated = false;
        FontFamily = Look.Font;
        FontSize = 12;
        var root = (Grid)System.Windows.Markup.XamlReader.Parse("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Border x:Name="Glass" CornerRadius="16" />
              <Border x:Name="Tint" CornerRadius="16" BorderThickness="1" BorderBrush="#40FFFFFF" />
              <DockPanel>
                <Grid DockPanel.Dock="Top" Height="34">
                  <StackPanel Orientation="Horizontal" Margin="14,0" VerticalAlignment="Center">
                    <TextBlock x:Name="Caption" FontSize="13" FontWeight="SemiBold" MaxWidth="220" TextTrimming="CharacterEllipsis" />
                    <TextBlock x:Name="Count" FontSize="12" Opacity="0.6" Margin="8,1,0,0" />
                  </StackPanel>
                  <Thumb x:Name="Head"><Thumb.Template><ControlTemplate><Border Background="Transparent" /></ControlTemplate></Thumb.Template></Thumb>
                </Grid>
                <ScrollViewer x:Name="Body" VerticalScrollBarVisibility="Hidden" Focusable="False" Margin="10,0,10,10">
                  <ItemsControl x:Name="List" Background="Transparent">
                    <ItemsControl.ItemsPanel><ItemsPanelTemplate><WrapPanel /></ItemsPanelTemplate></ItemsControl.ItemsPanel>
                    <ItemsControl.ItemTemplate><DataTemplate>
                      <Border x:Name="Cell" Width="84" Height="88" CornerRadius="10" Background="Transparent" ToolTip="{Binding Name}">
                        <StackPanel>
                          <Image Source="{Binding Tile}" Width="66" Height="66" Margin="0,-1,0,-4" />
                          <TextBlock Text="{Binding Name}" TextAlignment="Center" TextTrimming="CharacterEllipsis" Margin="4,0" />
                        </StackPanel>
                      </Border>
                      <DataTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Cell" Property="Background" Value="#30808080" /></Trigger></DataTemplate.Triggers>
                    </DataTemplate></ItemsControl.ItemTemplate>
                  </ItemsControl>
                </ScrollViewer>
              </DockPanel>
              <Thumb x:Name="Grip" Width="18" Height="18" HorizontalAlignment="Right" VerticalAlignment="Bottom" Cursor="SizeNWSE">
                <Thumb.Template><ControlTemplate><Grid Background="Transparent"><Path Data="M11,5 L5,11 M11,9 L9,11" Stroke="#90A0A0A0" StrokeThickness="1.4" /></Grid></ControlTemplate></Thumb.Template>
              </Thumb>
            </Grid>
            """);
        Content = root;
        (glassBorder, tint, list, count) = ((Border)root.FindName("Glass"), (Border)root.FindName("Tint"), (ItemsControl)root.FindName("List"), (TextBlock)root.FindName("Count"));
        ((TextBlock)root.FindName("Caption")).Text = IsFolder ? Shell.Name(box.Id) : IsWidget ? DeskWidgets.Name(box.Id) : box.Id;
        var (head, grip) = ((Thumb)root.FindName("Head"), (Thumb)root.FindName("Grip"));
        body = (ScrollViewer)root.FindName("Body");
        if (IsWidget) body.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        if (IsCard = DeskWidgets.IsCard(box.Id))
        {
            ((UIElement)root.Children[2]).Visibility = tint.Visibility = glassBorder.Visibility = Visibility.Collapsed;
            (head.Parent as Grid)!.Children.Remove(head);
            root.Children.Insert(3, head); // 整張都可以拖
        }
        if (DeskWidgets.IsText(box.Id))
        {
            body.Content = editor = DeskWidgets.Editor(box);
            editor.TextChanged += (_, _) => (Box.Text, unsaved) = (editor.Text, true);
        }

        head.DragDelta += (_, e) => (Left, Top) = owner.Snap(this, new(Left + e.HorizontalChange, Top + e.VerticalChange, Width, Height));
        head.DragCompleted += (_, e) =>
        {
            if (e.HorizontalChange == 0 && e.VerticalChange == 0) return;
            (Box.X, Box.Y) = (Left - owner.Screen.X, Top - owner.Screen.Y);
            Place(true);
        };
        head.MouseDoubleClick += (_, _) =>
        {
            if (IsCard) { if (box.Id != DeskWidgets.Clock) owner.AskCity(); return; }
            Box.Folded = !Box.Folded; Place(true);
        };
        grip.DragDelta += (_, e) => { Width = Math.Max(IsWidget ? Boxes.Cell * 2 + Boxes.Pad : 108, Width + e.HorizontalChange); Height = Math.Max(Boxes.Head + Boxes.Cell, Height + e.VerticalChange); };
        if (IsCard) grip.DragDelta += (_, _) => { var (_, _, w, h) = DeskWidgets.All.First(a => a.Id == box.Id); Width = Math.Max(Width, 140 * w / h); Height = Width * h / w; };
        grip.DragCompleted += (_, _) =>
        {
            if (!IsWidget) // 對齊整個圖示，不留半格空白
                (Width, Height) = (24 + 84 * Math.Max(1, Math.Round((Width - 24) / 84)), Boxes.Head + Boxes.Cell * Math.Max(1, Math.Round((Height - Boxes.Head) / Boxes.Cell)));
            (Box.Width, Box.Height, Box.Folded) = (Width, Height, false);
            Place(true);
        };

        list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            (press, pressed) = (e.GetPosition(this), EntryAt(e));
            if (e.ClickCount == 2 && pressed is { } entry) { pressed = null; Shell.Launch(entry.Id); }
        };
        list.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || pressed is not { } entry || (e.GetPosition(this) - press).Length < 6) return;
            pressed = null;
            if (IsFile(entry)) DragDrop.DoDragDrop(list, new DataObject(DataFormats.FileDrop, new[] { entry.Id }), DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
            else DragDrop.DoDragDrop(list, new DataObject(Launcher.DragFormat, entry.Id), DragDropEffects.Link); // 只能拖到 Dock 釘選
        };
        DragOver += (_, e) =>
        {
            e.Effects = !e.Data.GetDataPresent(DataFormats.FileDrop) || IsDrives && EntryAt(e) == null ? DragDropEffects.None : e.AllowedEffects.HasFlag(DragDropEffects.Move) ? DragDropEffects.Move : e.AllowedEffects & DragDropEffects.Copy;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
            if (IsDrives) { if (EntryAt(e) is { } drive) Shell.Transfer(files, drive.Id, false); } // 放到磁碟圖示上：複製過去
            else Boxes.Receive(Box, IsFolder, files, e.AllowedEffects.HasFlag(DragDropEffects.Move));
            e.Effects = DragDropEffects.None; // 由這裡搬移；回報「移動」的話，來源程式會自己再刪一次原檔
            e.Handled = true;
        };
        Closing += (_, _) => Hide();
        SourceInitialized += (_, _) => Shell.MakeOverlay(Handle = new WindowInteropHelper(this).Handle, typing: editor != null);
        Place(false);
    }

    /// <summary>系統圖示，以及代表整個資料夾的「還有 N 個」，都不能搬動或刪除。</summary>
    bool IsFile(AppEntry entry) => !IsDrives && Path.IsPathRooted(entry.Id) && entry.Id != Box.Id && entry.Id != Boxes.Desktop;

    static AppEntry? EntryAt(RoutedEventArgs e) => (e.OriginalSource as FrameworkElement)?.DataContext as AppEntry;

    /// <summary>每 2 秒呼叫：存下剛打的字；時鐘與月曆只在內容改變時重畫。</summary>
    public void Update()
    {
        if (unsaved) { unsaved = false; owner.Save(); }
        if (editor != null) return;
        var key = IsCard ? DeskWidgets.Key(Box.Id, dark) : $"{DateTime.Today:d}{month:d}{owner.Plan}";
        if (key == drawn) return;
        drawn = key;
        if (IsCard)
        {
            var root = (Grid)Content;
            if (root.Children[0] is DeskWidgets.Card) root.Children.RemoveAt(0);
            root.Children.Insert(0, new DeskWidgets.Card(Box.Id, dark));
            return;
        }
        body.Content = DeskWidgets.MonthGrid(month, owner.Plan,
            step => { month = step == 0 ? DateTime.Today : month.AddMonths(step); Update(); },
            day => owner.AddWidget(DeskWidgets.Plan).Write($"{day.Month}/{day.Day} "));
    }

    /// <summary>在最後加一行並把游標放過去。</summary>
    void Write(string line)
    {
        if (editor == null) return;
        editor.AppendText((editor.Text == "" || editor.Text.EndsWith('\n') ? "" : "\n") + line);
        Box.Folded = false;
        Place(true);
        Activate();
        editor.Focus();
        editor.CaretIndex = editor.Text.Length;
    }

    /// <summary>螢幕變小時移回看得到的地方，但不改變記住的位置。</summary>
    void Place(bool save)
    {
        var s = owner.Screen;
        double w = Math.Min(Box.Width, s.Width), h = Box.Folded ? 34 : Math.Min(Box.Height, s.Height);
        Shell.Place(this, new(s.X + Math.Clamp(Box.X, 0, s.Width - w), s.Y + Math.Clamp(Box.Y, 0, s.Height - h), w, h), owner.Dpi);
        glassBorder.Background = Look.GlassBrush(glass, s, new(Left, Top, Width, Height));
        if (save) owner.Save();
    }

    public void ApplyLook(BitmapSource? glass, bool dark)
    {
        (this.glass, this.dark) = (glass, dark);
        Foreground = dark ? Brushes.White : new SolidColorBrush(Color.FromRgb(25, 25, 28));
        bool note = Box.Id.StartsWith(DeskWidgets.Note);
        if (note) Foreground = new SolidColorBrush(Color.FromRgb(60, 50, 10));
        if (editor != null) editor.Foreground = editor.CaretBrush = Foreground;
        tint.Background = new SolidColorBrush(note ? Color.FromArgb(235, 255, 236, 140) : dark ? Color.FromArgb(130, 24, 24, 30) : Color.FromArgb(130, 255, 255, 255));
        glassBorder.Opacity = tint.Opacity = 1 - owner.Transparency * 0.95; // 完全透明的話滑鼠會點到後面
        Place(false);
        if (IsWidget) Update();
    }

    /// <summary>在背景執行緒呼叫：只為新出現的檔案產生圖示。</summary>
    public void Load(List<(string Id, string Name)> files, int total, int size)
    {
        if (Reload) { Reload = false; cache.Clear(); }
        var entries = new List<AppEntry>();
        foreach (var (id, name) in files)
        {
            if (!cache.TryGetValue(id, out var entry) || entry.Name != name) cache[id] = entry = new(id, name, "", Look.TileFor(id, name, size));
            entries.Add(entry);
        }
        foreach (var gone in cache.Keys.Except(files.Select(f => f.Id), StringComparer.OrdinalIgnoreCase).ToList()) cache.Remove(gone);
        if (entries.SequenceEqual(shown)) return;
        shown = entries;
        Dispatcher.BeginInvoke(() => { list.ItemsSource = entries; count.Text = total > 0 ? total.ToString() : "沒有檔案"; });
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        var menu = new ContextMenu { Resources = Menus.Theme(dark), PlacementTarget = this, Placement = PlacementMode.MousePoint };
        if (EntryAt(e) is { } entry)
        {
            menu.Items.Add("開啟", () => Shell.Launch(entry.Id));
            if (IsDrives) menu.Items.Add("退出", () => Boxes.Eject(entry));
            if (IsFile(entry))
            {
                menu.Items.Add("在檔案總管中顯示", () => Shell.Launch("explorer.exe", $"/select,\"{entry.Id}\""));
                menu.Items.Add(Directory.Exists(entry.Id) ? "把資料夾移到資源回收筒" : "移到資源回收筒", () => Shell.Recycle([entry.Id]));
            }
            menu.Items.Add(new Separator());
        }
        if (IsFolder) menu.Items.Add("開啟資料夾", () => Shell.Launch(Box.Id));
        if (Box.Id is DeskWidgets.Weather or DeskWidgets.Sun) Widgets.AddCity(menu.Items, owner.Settings);
        if (!IsCard) menu.Items.Add(Box.Folded ? "展開" : "收合", () => { Box.Folded = !Box.Folded; Place(true); });
        if (!IsCard) menu.Items.AddSlider("透明度", 0, 1, owner.Transparency, value => owner.Transparency = value);
        menu.Closed += (_, _) => owner.Save();
        menu.Items.Add("新增資料夾格子⋯", owner.AddFolder);
        menu.Items.Add("重新排列格子", owner.Rearrange);
        if (Box.Id != Media.Other) menu.Items.Add(IsWidget ? "移除" : "移除這個格子（不刪檔案）", () => owner.Remove(this));
        else menu.Items.Add(new MenuItem { Header = "「其他」放未分類的檔案，不能移除", IsEnabled = false });
        owner.OpenMenu(menu);
    }
}
