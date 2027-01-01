using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MiniDock;

/// <summary>一個格子的設定。Id 是檔案類型（例如「圖片」）或資料夾路徑；位置以主螢幕左上角為準。</summary>
class Box
{
    public string Id { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = Boxes.Cell * 4 + Boxes.Pad;
    public double Height { get; set; } = Boxes.Head + Boxes.Cell;
    public bool Folded { get; set; }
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
    double dpi = 1;

    public Rect Screen { get; private set; }
    static string Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    public Boxes(Settings settings, nint dock, BitmapSource? glass, bool dark, Rect screen, double dpi)
    {
        (this.settings, this.dock) = (settings, dock);
        (this.glass, this.dark, Screen, this.dpi) = (glass, dark, screen, dpi);
        if (settings.Boxes.Count == 0) Arrange();
        if (!settings.Boxes.Any(b => b.Id == Media.Other)) settings.Boxes.Add(new() { Id = Media.Other, X = 16, Y = 48 }); // 沒有專屬格子的檔案都放這裡，不會有檔案看不到
        settings.Save();
        foreach (var box in settings.Boxes) Open(box);
        if (settings.BoxesHideIcons && Shell.DesktopIcons) Shell.ToggleDesktopIcons();
        Refresh();
    }

    /// <summary>第一次開啟：每種類型一格，從右上角往下排，滿了就往左一欄。</summary>
    void Arrange()
    {
        double x = Screen.Width, y = double.MaxValue;
        foreach (var group in Media.DesktopStacks(int.MaxValue).GroupBy(f => f.Group))
        {
            var box = new Box { Id = group.Key, Height = Head + Cell * (group.Count() > 4 ? 2 : 1) };
            if (y + box.Height > Screen.Height - 110) (x, y) = (x - box.Width - 16, 48);
            if (x < 0) (x, y) = (16, 48);
            (box.X, box.Y) = (x, y);
            y += box.Height + 14;
            settings.Boxes.Add(box);
        }
    }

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
        (this.glass, this.dark, Screen) = (glass, dark, screen);
        foreach (var window in windows)
        {
            if (dpi != this.dpi) window.Reload = true;
            window.ApplyLook(glass, dark);
        }
        this.dpi = dpi;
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

    public void Save() => settings.Save();

    public void OpenMenu(ContextMenu menu)
    {
        Shell.SetForegroundWindow(dock); // 否則點選單外面時不會關閉
        menu.IsOpen = true;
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

    /// <summary>只移除格子，不動檔案。</summary>
    public void Remove(BoxWindow window)
    {
        settings.Boxes.Remove(window.Box);
        windows.Remove(window);
        window.Close();
        Save();
        Refresh();
    }

    /// <summary>重新排列：清掉類型格子的位置，資料夾格子保留。</summary>
    public void Rearrange()
    {
        foreach (var window in windows.Where(w => !w.IsFolder).ToList()) { settings.Boxes.Remove(window.Box); windows.Remove(window); window.Close(); }
        var folders = settings.Boxes.ToList();
        Arrange();
        if (!settings.Boxes.Any(b => b.Id == Media.Other)) settings.Boxes.Add(new() { Id = Media.Other, X = 16, Y = 48 });
        Save();
        foreach (var box in settings.Boxes.Except(folders).ToList()) Open(box);
        Refresh();
    }

    /// <summary>在背景讀檔案清單，有變動才更新畫面。前一次還沒讀完就略過，慢速磁碟不會越積越多。</summary>
    public void Refresh()
    {
        if (busy) return;
        busy = true;
        var targets = windows.ToList();
        int size = (int)(48 * dpi / (1 - 2 * Look.Margin));
        Media.Background(() =>
        {
            try
            {
                var ids = targets.Select(w => w.Box.Id).ToHashSet();
                var stacks = Media.DesktopStacks(int.MaxValue).ToLookup(f => ids.Contains(f.Group) ? f.Group : Media.Other, f => (f.Id, f.Name));
                foreach (var window in targets)
                {
                    if (closed) return;
                    var files = window.IsFolder ? Media.Listing(window.Box.Id) : [.. stacks[window.Box.Id]];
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
    public readonly bool IsFolder;
    public volatile bool Reload; // 縮放比例改變，重做圖示
    public nint Handle { get; private set; }

    public BoxWindow(Boxes owner, Box box)
    {
        (this.owner, Box, IsFolder) = (owner, box, Path.IsPathRooted(box.Id));
        Title = "MiniDock Box";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = AllowDrop = true;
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
                <ScrollViewer VerticalScrollBarVisibility="Hidden" Focusable="False" Margin="10,0,10,10">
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
        ((TextBlock)root.FindName("Caption")).Text = IsFolder ? Shell.Name(box.Id) : box.Id;
        var (head, grip) = ((Thumb)root.FindName("Head"), (Thumb)root.FindName("Grip"));

        head.DragDelta += (_, e) => { Left += e.HorizontalChange; Top += e.VerticalChange; };
        head.DragCompleted += (_, e) =>
        {
            if (e.HorizontalChange == 0 && e.VerticalChange == 0) return;
            (Box.X, Box.Y) = (Math.Round((Left - owner.Screen.X) / 8) * 8, Math.Round((Top - owner.Screen.Y) / 8) * 8); // 對齊 8 點格線，容易排整齊
            Place(true);
        };
        head.MouseDoubleClick += (_, _) => { Box.Folded = !Box.Folded; Place(true); };
        grip.DragDelta += (_, e) => { Width = Math.Max(Boxes.Cell * 2 + Boxes.Pad, Width + e.HorizontalChange); Height = Math.Max(Boxes.Head + Boxes.Cell, Height + e.VerticalChange); };
        grip.DragCompleted += (_, _) => { (Box.Width, Box.Height, Box.Folded) = (Width, Height, false); Place(true); };

        list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            (press, pressed) = (e.GetPosition(this), EntryAt(e));
            if (e.ClickCount == 2 && pressed is { } entry) { pressed = null; Shell.Launch(entry.Id); }
        };
        list.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || pressed is not { } entry || (e.GetPosition(this) - press).Length < 6) return;
            pressed = null;
            DragDrop.DoDragDrop(list, new DataObject(DataFormats.FileDrop, new[] { entry.Id }), DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        };
        DragOver += (_, e) =>
        {
            e.Effects = !e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.None : e.AllowedEffects.HasFlag(DragDropEffects.Move) ? DragDropEffects.Move : e.AllowedEffects & DragDropEffects.Copy;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) Boxes.Receive(Box, IsFolder, files, e.AllowedEffects.HasFlag(DragDropEffects.Move));
            e.Effects = DragDropEffects.None; // 由這裡搬移；回報「移動」的話，來源程式會自己再刪一次原檔
            e.Handled = true;
        };
        Closing += (_, _) => Hide();
        SourceInitialized += (_, _) => Shell.MakeOverlay(Handle = new WindowInteropHelper(this).Handle);
        Place(false);
    }

    static AppEntry? EntryAt(MouseEventArgs e) => (e.OriginalSource as FrameworkElement)?.DataContext as AppEntry;

    /// <summary>螢幕變小時移回看得到的地方，但不改變記住的位置。</summary>
    void Place(bool save)
    {
        var s = owner.Screen;
        (Width, Height) = (Math.Min(Box.Width, s.Width), Box.Folded ? 34 : Math.Min(Box.Height, s.Height));
        (Left, Top) = (s.X + Math.Clamp(Box.X, 0, s.Width - Width), s.Y + Math.Clamp(Box.Y, 0, s.Height - Height));
        glassBorder.Background = Look.GlassBrush(glass, s, new(Left, Top, Width, Height));
        if (save) owner.Save();
    }

    public void ApplyLook(BitmapSource? glass, bool dark)
    {
        (this.glass, this.dark) = (glass, dark);
        Foreground = dark ? Brushes.White : new SolidColorBrush(Color.FromRgb(25, 25, 28));
        tint.Background = new SolidColorBrush(dark ? Color.FromArgb(130, 24, 24, 30) : Color.FromArgb(130, 255, 255, 255));
        Place(false);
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
            menu.Items.Add("在檔案總管中顯示", () => Shell.Launch("explorer.exe", $"/select,\"{entry.Id}\""));
            menu.Items.Add("移到資源回收筒", () => Shell.Recycle([entry.Id]));
            menu.Items.Add(new Separator());
        }
        if (IsFolder) menu.Items.Add("開啟資料夾", () => Shell.Launch(Box.Id));
        menu.Items.Add(Box.Folded ? "展開" : "收合", () => { Box.Folded = !Box.Folded; Place(true); });
        menu.Items.Add("新增資料夾格子⋯", owner.AddFolder);
        menu.Items.Add("重新排列格子", owner.Rearrange);
        if (Box.Id != Media.Other) menu.Items.Add("移除這個格子（不刪檔案）", () => owner.Remove(this));
        owner.OpenMenu(menu);
    }
}
