using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace MiniDock;

/// <summary>Dock 上方的視窗即時預覽。畫面由 Windows（DWM）直接合成，不需要擷取螢幕。</summary>
class WindowPreview : Window
{
    const double CellWidth = 232, ImageWidth = 216, ImageHeight = 135, Head = 30, Pad = 8;

    public readonly Item Item;
    public readonly List<nint> Windows;
    readonly List<nint> thumbnails = [];

    public WindowPreview(Item item, double center, double bottom, Rect screen, bool dark, double dpi, Action used)
    {
        Item = item;
        Windows = item.Windows;
        var shown = Windows.Take(Math.Max(1, (int)((screen.Width - 40) / CellWidth))).ToList();
        Title = "MiniDock Preview";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = ShowActivated = false;
        Topmost = true;
        FontFamily = Look.Font;
        FontSize = 12;
        Foreground = dark ? Brushes.White : Brushes.Black;
        Background = new SolidColorBrush(dark ? Color.FromRgb(38, 38, 42) : Color.FromRgb(246, 246, 248));
        Width = shown.Count * CellWidth;
        Height = Head + ImageHeight + Pad;
        Shell.Place(this, new(Math.Clamp(center - Width / 2, screen.Left + 8, Math.Max(screen.Left + 8, screen.Right - Width - 8)), bottom - Height, Width, Height), dpi);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var hwnd in shown)
        {
            var close = new TextBlock { Text = "×", FontSize = 17, Width = 28, TextAlignment = TextAlignment.Center, Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(close, System.Windows.Controls.Dock.Right);
            close.MouseLeftButtonUp += (_, e) => { e.Handled = true; Shell.Close(hwnd); };
            var head = new DockPanel { Height = Head, Children = { close, new TextBlock { Text = Shell.WindowTitle(hwnd), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center } } };
            DockPanel.SetDock(head, System.Windows.Controls.Dock.Top);
            var cell = new DockPanel
            {
                Width = CellWidth, Background = Brushes.Transparent,
                Children = { head, new Image { Source = item.Tile, Width = 72, Height = 72 } }, // 即時畫面會蓋在圖示上
            };
            head.Margin = new(Pad + 2, 0, 0, 0);
            cell.MouseEnter += (_, _) => cell.Background = new SolidColorBrush(Color.FromArgb(50, 128, 128, 128));
            cell.MouseLeave += (_, _) => cell.Background = Brushes.Transparent;
            cell.MouseLeftButtonUp += (_, _) => { Shell.Activate(hwnd); used(); };
            row.Children.Add(cell);
        }
        Content = row;

        SourceInitialized += (_, _) =>
        {
            nint handle = new WindowInteropHelper(this).Handle;
            Shell.MakeOverlay(handle);
            Shell.RoundCorners(handle);
            for (int i = 0; i < shown.Count; i++)
            {
                var area = new Rect(i * CellWidth + Pad, Head, ImageWidth, ImageHeight);
                area.Scale(dpi, dpi);
                thumbnails.Add(Shell.ShowThumbnail(handle, shown[i], area));
            }
        };
        Closed += (_, _) => thumbnails.ForEach(Shell.HideThumbnail);
    }

    public bool Contains(Point p) => new Rect(Left - 6, Top - 6, Width + 12, Height + 24).Contains(p);
}
