using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MiniDock;

/// <summary>拖出 Dock 的圖示：跟著游標走，放開後化成一團雲散開。獨立的小視窗，所以能離開 Dock 的範圍。</summary>
class Ghost : Window
{
    const double Area = 200, Duration = 0.45;

    readonly BitmapSource? tile;
    readonly double size, dpi;
    readonly FormattedText? label;
    readonly bool dark;
    TimeSpan start;
    double time = -1; // 雲朵進度 0→1，-1 = 還在拖曳

    public Ghost(BitmapSource? tile, double size, bool removable, bool dark, double dpi)
    {
        (this.tile, this.size, this.dark, this.dpi) = (tile, size, dark, dpi);
        if (removable) label = Look.Text("移除", 13, dark ? Brushes.White : Brushes.Black, dpi);
        Title = "MiniDock Ghost";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = null;
        ShowInTaskbar = ShowActivated = IsHitTestVisible = false;
        Topmost = true;
        Width = Height = Area;
        SourceInitialized += (_, _) => Shell.MakeOverlay(new WindowInteropHelper(this).Handle, true);
        Closed += (_, _) => CompositionTarget.Rendering -= Frame;
    }

    public void MoveTo(double x, double y)
    {
        if (IsVisible) { (Left, Top) = (x - Area / 2, y - Area / 2); return; }
        Shell.Place(this, new(x - Area / 2, y - Area / 2, Area, Area), dpi);
        Show();
    }

    public void Poof()
    {
        time = 0;
        CompositionTarget.Rendering += Frame;
    }

    void Frame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (start == TimeSpan.Zero) start = now;
        time = (now - start).TotalSeconds / Duration;
        if (time >= 1) Close(); else InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var center = new Point(Area / 2, Area / 2);
        double shrink = time < 0 ? 1 : 1 - time * 4; // 圖示先縮進雲裡
        if (tile != null && shrink > 0)
        {
            double s = size * shrink / (1 - 2 * Look.Margin);
            dc.PushOpacity(shrink);
            dc.DrawImage(tile, new Rect(center.X - s / 2, center.Y - s / 2, s, s));
            dc.Pop();
        }
        if (time >= 0) { DrawCloud(dc, center); return; }
        if (label == null) return;
        var r = new Rect(center.X - label.Width / 2 - 12, center.Y - size / 2 - 38, label.Width + 24, label.Height + 11);
        dc.DrawRoundedRectangle(new SolidColorBrush(dark ? Color.FromArgb(240, 42, 42, 42) : Color.FromArgb(242, 250, 250, 250)), new Pen(new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)), 1), r, r.Height / 2, r.Height / 2);
        dc.DrawText(label, new Point(r.X + 12, r.Y + 5));
    }

    /// <summary>一圈大小不一、邊緣柔和的白色煙團：向外擴散、淡出。</summary>
    void DrawCloud(DrawingContext dc, Point center)
    {
        double spread = 1 - Math.Pow(1 - time, 3);
        var smoke = new RadialGradientBrush();
        smoke.GradientStops.Add(new(Color.FromArgb(255, 255, 255, 255), 0));
        smoke.GradientStops.Add(new(Color.FromArgb(235, 246, 248, 251), 0.55));
        smoke.GradientStops.Add(new(Color.FromArgb(120, 222, 227, 235), 0.8));
        smoke.GradientStops.Add(new(Color.FromArgb(0, 205, 212, 224), 1));
        dc.PushOpacity(Math.Min(1, (1 - time) * 1.6));
        for (int i = 0; i < 14; i++)
        {
            bool inner = i >= 9;
            double angle = i * (inner ? 1.257 : 0.698) + (inner ? 0.5 : 0), vary = 0.8 + i * 7 % 5 * 0.1;
            double distance = size * (inner ? 0.1 + 0.32 * spread : 0.2 + 0.6 * spread) * vary;
            double radius = size * (inner ? 0.5 : 0.42) * vary * Math.Min(1, time * 6 + 0.35) * (1 - 0.65 * time * time);
            dc.DrawEllipse(smoke, null, new(center.X + Math.Cos(angle) * distance, center.Y + Math.Sin(angle) * distance * 0.8), radius, radius);
        }
        dc.Pop();
    }
}
