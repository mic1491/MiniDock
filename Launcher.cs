using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MiniDock;

record AppEntry(string Id, string Name, string Group, BitmapSource Tile);

/// <summary>啟動台，也用來展開資料夾：置中顯示在 Dock 上方。圖示由背景執行緒逐一載入，關閉後全部釋放。</summary>
class Launcher : Window
{
    public const string DragFormat = "MiniDock.App";

    readonly ObservableCollection<AppEntry> apps = [];
    volatile bool closed;
    Point press;
    Border? cell; // 方向鍵選取的項目

    public readonly string Id;

    /// <param name="id">Shell.Launcher，Widgets.Desktop（依類型分組），或要展開的資料夾。</param>
    public Launcher(string id, double center, BitmapSource? glass, bool dark, Rect screen, Rect dock, double dpi)
    {
        Id = id;
        bool desktop = id == Widgets.Desktop, folder = !desktop && id != Shell.Launcher;
        Title = "MiniDock Launcher";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = null;
        ShowInTaskbar = false;
        Topmost = true;
        FontFamily = Look.Font;
        FontSize = 12;
        Foreground = dark ? Brushes.White : new SolidColorBrush(Color.FromRgb(25, 25, 28));
        Width = Math.Min(folder ? 470 : 760, screen.Width - 40);
        Height = Math.Min(folder ? 430 : 560, dock.Top - screen.Top - 90);
        Shell.Place(this, new(Math.Clamp(center - Width / 2, screen.Left + 8, screen.Right - Width - 8), dock.Top - Height - 50, Width, Height), dpi); // 留空間給放大的圖示

        var root = (Grid)System.Windows.Markup.XamlReader.Parse("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Grid.Resources>
                <DataTemplate x:Key="Head">
                  <TextBlock Margin="10,8,0,6" FontSize="13" FontWeight="SemiBold"><Run Text="{Binding Name, Mode=OneWay}" /><Run Text="  " /><Run Text="{Binding ItemCount, Mode=OneWay}" FontWeight="Normal" /></TextBlock>
                </DataTemplate>
              </Grid.Resources>
              <Border x:Name="Glass" CornerRadius="24" />
              <Border x:Name="Tint" CornerRadius="24" BorderThickness="1" BorderBrush="#50FFFFFF" />
              <DockPanel Margin="22,18,22,10">
                <Border DockPanel.Dock="Top" CornerRadius="9" Background="#30808080" Width="260" Height="32" Margin="0,0,0,14">
                  <Grid>
                    <TextBlock x:Name="Hint" Text="搜尋應用程式" Opacity="0.6" FontSize="13" HorizontalAlignment="Center" VerticalAlignment="Center" />
                    <TextBox x:Name="Search" Background="Transparent" BorderThickness="0" FontSize="13" Padding="10,0" VerticalContentAlignment="Center"
                             Foreground="{Binding Foreground, RelativeSource={RelativeSource AncestorType=Window}}" CaretBrush="{Binding Foreground, RelativeSource={RelativeSource AncestorType=Window}}" />
                  </Grid>
                </Border>
                <ScrollViewer VerticalScrollBarVisibility="Hidden" Focusable="False">
                  <ItemsControl x:Name="List">
                    <ItemsControl.ItemsPanel><ItemsPanelTemplate><WrapPanel HorizontalAlignment="{Binding Tag, RelativeSource={RelativeSource AncestorType=ItemsControl}}" /></ItemsPanelTemplate></ItemsControl.ItemsPanel>
                    <ItemsControl.ItemTemplate><DataTemplate>
                      <Border x:Name="Cell" Width="102" Height="112" CornerRadius="12" Background="Transparent">
                        <StackPanel>
                          <Image Source="{Binding Tile}" Width="86" Height="86" Margin="0,-2,0,-6" />
                          <TextBlock Text="{Binding Name}" TextAlignment="Center" TextTrimming="CharacterEllipsis" Margin="5,0" />
                        </StackPanel>
                      </Border>
                      <DataTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Cell" Property="Background" Value="#30808080" /></Trigger></DataTemplate.Triggers>
                    </DataTemplate></ItemsControl.ItemTemplate>
                  </ItemsControl>
                </ScrollViewer>
              </DockPanel>
            </Grid>
            """);
        ((Border)root.FindName("Glass")).Background = Look.GlassBrush(glass, screen, new(Left, Top, Width, Height));
        ((Border)root.FindName("Tint")).Background = new SolidColorBrush(dark ? Color.FromArgb(150, 24, 24, 30) : Color.FromArgb(150, 255, 255, 255));
        Content = root;
        if (folder || desktop) ((TextBlock)root.FindName("Hint")).Text = Shell.Name(id);

        var list = (ItemsControl)root.FindName("List");
        var search = (TextBox)root.FindName("Search");
        var view = CollectionViewSource.GetDefaultView(apps);
        view.Filter = a => ((AppEntry)a).Name.Contains(search.Text, StringComparison.CurrentCultureIgnoreCase);
        list.Tag = desktop ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        list.ItemsSource = view;
        if (desktop)
        {
            view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));
            list.GroupStyle.Add(new GroupStyle { HeaderTemplate = (DataTemplate)root.FindResource("Head") });
        }
        search.TextChanged += (_, _) =>
        {
            Select(null);
            ((UIElement)root.FindName("Hint")).Visibility = search.Text == "" ? Visibility.Visible : Visibility.Hidden;
            view.Refresh();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Enter && (cell?.DataContext as AppEntry ?? view.Cast<AppEntry>().FirstOrDefault()) is { } entry) Open(entry);
            else if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down && Cells(list).ToList() is { Count: > 0 } cells)
            {
                e.Handled = true;
                Select(Next(cells, e.Key));
            }
        };
        list.PreviewMouseLeftButtonDown += (_, e) => press = e.GetPosition(this);
        list.MouseLeftButtonUp += (_, e) => { if (EntryAt(e) is { } entry) Open(entry); };
        list.MouseMove += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed && (e.GetPosition(this) - press).Length > 8 && EntryAt(e) is { } entry)
                DragDrop.DoDragDrop(list, new DataObject(DragFormat, entry.Id), DragDropEffects.Link); // 拖到 Dock = 釘選
        };
        Deactivated += (_, _) => { if (!closed) Close(); };
        Closing += (_, _) => { closed = true; Hide(); };
        Closed += (_, _) => { apps.Clear(); GC.Collect(); };
        Loaded += (_, _) =>
        {
            Activate();
            search.Focus();
            root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        };

        Media.Background(() => Load((int)(62 * dpi / (1 - 2 * Look.Margin))));
    }

    void Load(int size)
    {
        foreach (var (id, name, group) in Id == Widgets.Desktop ? Media.DesktopStacks() : (Id == Shell.Launcher ? Shell.InstalledApps() : Media.Recent(Id)).Select(a => (a.Id, a.Name, "")))
        {
            if (closed) break;
            var entry = new AppEntry(id, name, group, Look.TileFor(id, name, size));
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (!closed) apps.Add(entry); });
        }
    }

    // ───── 方向鍵 ─────

    void Select(Border? next)
    {
        cell?.ClearValue(Border.BackgroundProperty);
        cell = next;
        if (cell == null) return;
        cell.Background = new SolidColorBrush(Color.FromArgb(150, 10, 132, 255));
        cell.BringIntoView();
    }

    static IEnumerable<Border> Cells(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Border { Name: "Cell" } found) yield return found;
            else foreach (var inner in Cells(child)) yield return inner;
        }
    }

    /// <summary>上下移動時，跳到相鄰那一排水平位置最接近的項目；分組顯示時也適用。</summary>
    Border Next(List<Border> cells, Key key)
    {
        int at = cell == null ? -1 : cells.IndexOf(cell);
        if (at < 0) return cells[0];
        if (key is Key.Left or Key.Right) return cells[Math.Clamp(at + (key == Key.Left ? -1 : 1), 0, cells.Count - 1)];
        int sign = key == Key.Up ? -1 : 1;
        var from = cell!.TranslatePoint(default, this);
        return cells.Select(c => (Cell: c, At: c.TranslatePoint(default, this) - from)).Where(c => c.At.Y * sign > 1)
            .OrderBy(c => c.At.Y * sign).ThenBy(c => Math.Abs(c.At.X)).FirstOrDefault().Cell ?? cell;
    }

    static AppEntry? EntryAt(MouseEventArgs e) => (e.OriginalSource as FrameworkElement)?.DataContext as AppEntry;

    void Open(AppEntry entry)
    {
        Shell.Launch(entry.Id);
        if (!closed) Close();
    }
}
