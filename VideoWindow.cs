using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace MiniDock;

/// <summary>浮動播放：永遠在最上層的小視窗。拖動移動並吸附螢幕邊緣，拖四個角縮放，點一下暫停。</summary>
class VideoWindow : Window
{
    const double Gap = 12, Near = 14, Smallest = 220;

    readonly Rect area;
    readonly double dpi;
    readonly MediaElement video = new() { LoadedBehavior = MediaState.Manual, ScrubbingEnabled = true };
    readonly DockPanel bar = new() { Margin = new(8), VerticalAlignment = VerticalAlignment.Bottom };
    readonly Slider progress = new() { IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    readonly Path play = ControlCenter.Icon(ControlCenter.PauseIcon, Brushes.White), speaker = ControlCenter.Icon(ControlCenter.SpeakerIcon, Brushes.White);
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    double aspect = 16 / 9.0;
    bool playing = true, following, dragged;
    Point grabbed;
    Rect before;

    public VideoWindow(string path, TimeSpan start, Rect area, double dpi, Action failed)
    {
        (this.area, this.dpi) = (area, dpi);
        Title = "MiniDock Video";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = ShowActivated = false;
        Topmost = true;
        Background = Brushes.Black;
        Resources = Menus.Theme(true);
        Fit();

        var close = Button(ControlCenter.Icon("M4,4 L12,12 M12,4 L4,12", Brushes.White), Close);
        (close.HorizontalAlignment, close.VerticalAlignment, close.Margin) = (HorizontalAlignment.Right, VerticalAlignment.Top, new(8));
        var sound = new Slider { Maximum = 1, Value = video.Volume, Width = 64, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        sound.ValueChanged += (_, e) => { video.Volume = e.NewValue; Mute(false); };
        progress.ValueChanged += (_, e) => { if (!following) video.Position = TimeSpan.FromSeconds(e.NewValue); };
        var mute = Button(speaker, () => Mute(!video.IsMuted));
        mute.Margin = new(6, 0, 6, 0);
        DockPanel.SetDock(sound, System.Windows.Controls.Dock.Right);
        DockPanel.SetDock(mute, System.Windows.Controls.Dock.Right);
        var toggle = Button(play, Toggle);
        toggle.Margin = new(0, 0, 6, 0);
        foreach (var item in new UIElement[] { toggle, sound, mute, progress }) bar.Children.Add(item);

        var root = new Grid { Children = { video, Handle(Cursors.Arrow, (_, d) => Move(d)) } };
        foreach (var (x, y) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
        {
            var corner = Handle(x == y ? Cursors.SizeNWSE : Cursors.SizeNESW, (r, d) => Resize(r, x, y, d.X * x));
            (corner.Width, corner.Height) = (14, 14);
            corner.HorizontalAlignment = x < 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            corner.VerticalAlignment = y < 0 ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            root.Children.Add(corner);
        }
        root.Children.Add(bar);
        root.Children.Add(close);
        Content = root;

        void Controls(bool show) => bar.Visibility = close.Visibility = show ? Visibility.Visible : Visibility.Hidden;
        Controls(false);
        MouseEnter += (_, _) => { Follow(); Controls(true); timer.Start(); };
        MouseLeave += (_, _) => { Controls(false); timer.Stop(); };
        timer.Tick += (_, _) => Follow();
        video.MediaOpened += (_, _) =>
        {
            if (video.NaturalVideoHeight > 0) aspect = (double)video.NaturalVideoWidth / video.NaturalVideoHeight;
            if (video.NaturalDuration.HasTimeSpan) progress.Maximum = video.NaturalDuration.TimeSpan.TotalSeconds;
            Fit();
        };
        video.MediaEnded += (_, _) => { video.Position = TimeSpan.Zero; Toggle(); }; // 播完回到開頭並暫停
        video.MediaFailed += (_, _) => { Close(); failed(); };
        SourceInitialized += (_, _) => { nint handle = new WindowInteropHelper(this).Handle; Shell.MakeOverlay(handle); Shell.RoundCorners(handle); };
        Closed += (_, _) => { timer.Stop(); video.Close(); };
        video.Source = new Uri(path);
        video.Position = start;
        video.Play();
    }

    /// <summary>依影片比例決定大小，放在右下角。</summary>
    void Fit()
    {
        double w = Math.Min(380, 320 * aspect), h = w / aspect;
        Shell.Place(this, new(area.Right - w - Gap, area.Bottom - h - Gap, w, h), dpi);
    }

    void Toggle()
    {
        playing = !playing;
        if (playing) video.Play(); else video.Pause();
        play.Data = Geometry.Parse(playing ? ControlCenter.PauseIcon : ControlCenter.PlayIcon);
    }

    void Mute(bool muted) { video.IsMuted = muted; speaker.Opacity = muted ? 0.35 : 1; }

    void Follow()
    {
        if (progress.IsMouseCaptureWithin) return; // 正在拖進度
        following = true;
        progress.Value = video.Position.TotalSeconds;
        following = false;
    }

    void Move(Vector d)
    {
        static double Snap(double v, double low, double high) => Math.Abs(v - low) < Near ? low : Math.Abs(v - high) < Near ? high : v;
        Left = Snap(before.X + d.X, area.Left + Gap, area.Right - Width - Gap);
        Top = Snap(before.Y + d.Y, area.Top + Gap, area.Bottom - Height - Gap);
    }

    /// <summary>維持比例縮放，對角固定不動。</summary>
    void Resize(Rect r, int x, int y, double grow)
    {
        Width = Math.Clamp(r.Width + grow, Smallest, area.Width - Gap * 2);
        Height = Width / aspect;
        if (x < 0) Left = r.Right - Width;
        if (y < 0) Top = r.Bottom - Height;
    }

    /// <summary>透明的拖動區。用游標在螢幕上的位置計算，視窗跟著動也不會抖。</summary>
    Thumb Handle(Cursor cursor, Action<Rect, Vector> drag)
    {
        var clear = new FrameworkElementFactory(typeof(Border));
        clear.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var thumb = new Thumb { Cursor = cursor, Template = new ControlTemplate(typeof(Thumb)) { VisualTree = clear } };
        thumb.DragStarted += (_, _) => (grabbed, before, dragged) = (Shell.Cursor(), new(Left, Top, Width, Height), false);
        thumb.DragDelta += (_, _) =>
        {
            var d = (Shell.Cursor() - grabbed) / VisualTreeHelper.GetDpi(this).DpiScaleX;
            if (dragged |= d.Length > 4) drag(before, d);
        };
        thumb.DragCompleted += (_, _) => { if (!dragged) Toggle(); };
        return thumb;
    }

    static Border Button(Path icon, Action action) => ControlCenter.Press(new Border { Width = 26, Height = 26, CornerRadius = new(13), Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), Child = icon }, action);
}
