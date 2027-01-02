using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MiniDock;

class Item(string id, bool pinned)
{
    public readonly string Id = id;
    public readonly string Name = Shell.Name(id);
    public BitmapSource? Tile, OldTile; // OldTile：輪播淡出中的上一張
    public string? Photo;               // 輪播中的照片
    public double Fade = 1;
    public bool Loading;
    public string? Key = Widgets.Key(id); // 小工具目前畫的內容
    public bool Pinned = pinned;
    public List<nint> Windows = [];
    public double Show;                 // 0→1 出現／消失
    public double X, Size;              // 目前的中心位置與大小
    public double Shift;                // 重新排序時的滑動位移
    public double BounceTime = -1;      // 彈跳經過秒數，-1 = 靜止
    public bool Alert;                  // 有新訊息：顯示紅點，切換到該程式後消失
    public bool Alive => Pinned || Windows.Count > 0;
}

/// <summary>整個 Dock：單一透明視窗，自行繪製；靜止時不耗 GPU。</summary>
class DockWindow : Window
{
    const double Zoom = 1.75, Reach = 2.6, Gap = 8, Pad = 9, Bottom = 8, Divider = 17, Bounce = 0.62, PreviewWidth = 360, PreviewHeight = 226;

    readonly Settings settings;
    readonly List<Item> items = [];
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    MenuBar? bar;
    Boxes? boxes;
    Launcher? launcher;
    (string Id, long Time) closed;      // 剛關閉的啟動台或資料夾
    MediaPlayer? player;                // 同時只播一部影片
    VideoWindow? floating;
    Item? playing;
    Item? previewItem;                  // 大預覽：只保留滑鼠所在的那一張
    string? previewPath;
    BitmapSource? preview;
    double previewShow;
    WindowPreview? windows;             // 執行中程式的視窗預覽
    Item? quiet;
    int hoverTicks;
    bool dropping;                      // 有檔案正拖在 Dock 上方
    Item? dropTarget;
    Shell.AppBar space = null!;
    Hotkey hotkey = null!;
    BitmapSource? glass;
    string lookKey = "";
    bool dark, animating, inside, hidden, covered, menuOpen;
    int tick;
    double size, zoom, slide = 1, left, right, dividerX = -1;
    double dpi = 1;
    (double Size, double Transparency) settled; // 滑桿放開後的值；拖曳途中不重做圖示，也不重排其他視窗
    Rect screen;                        // 所在螢幕的範圍（DIP）
    Point mouse, press;
    Item? hover, pressed, dragged;
    Ghost? ghost;                       // 拖出 Dock 時跟著游標的圖示
    TimeSpan lastFrame;

    public DockWindow(Settings settings)
    {
        this.settings = settings;
        Title = "MiniDock";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = null;
        ShowInTaskbar = ShowActivated = false;
        Topmost = AllowDrop = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);

        Shell.UseScreen(settings.Screen);
        settled = (size = BaseSize, settings.Transparency);
        settings.Pins ??= Shell.DefaultPins();
        if (!settings.AppsPinned) AddPins(1, Shell.Launcher);
        if (!settings.DesktopPinned) AddPins(2, Widgets.Desktop);
        if (!settings.ClockPinned) AddPins(settings.Pins.IndexOf(Shell.RecycleBin) is var bin and >= 0 ? bin : settings.Pins.Count, Widgets.Calendar, Widgets.Clock);
        if (!settings.SystemPinned) AddPins(settings.Pins.IndexOf(Shell.RecycleBin) is var end and >= 0 ? end : settings.Pins.Count, Shell.Computer, Shell.ControlPanel, Shell.SettingsApp);
        settings.AppsPinned = settings.DesktopPinned = settings.ClockPinned = settings.SystemPinned = true;
        settings.Save();
        foreach (var id in settings.Pins) items.Add(new(id, true));
        timer.Tick += (_, _) => Tick();
        SourceInitialized += (_, _) =>
        {
            nint handle = new WindowInteropHelper(this).Handle;
            Shell.MakeOverlay(handle);
            space = new(handle, 3);
            Shell.WatchFlash(handle, Flashed);
            hotkey = new(handle, () => { closed = default; ToggleLauncher(Shell.Launcher, screen.Left + screen.Width / 2); }); // 沒有「點 Dock 時已先關閉」的問題，不必等 0.4 秒
            hotkey.Set(settings.LauncherKey);
            Tick();
            timer.Start();
        };
        Closed += (_, _) => { timer.Stop(); StopVideo(); floating?.Close(); launcher?.Close(); windows?.Close(); ghost?.Close(); space.Release(); bar?.Close(); boxes?.Close(); };
    }

    /// <summary>新版本加入的圖示，已經有的不重複加。</summary>
    void AddPins(int at, params string[] ids) =>
        settings.Pins!.InsertRange(Math.Min(at, settings.Pins.Count), ids.Except(settings.Pins).ToList());

    /// <summary>滑鼠移上去時的放大倍率。</summary>
    double Magnify => settings.ReduceMotion ? 1 : Zoom;
    double BaseSize => Math.Clamp(settings.DockSize, 36, 88);
    double PlateHeight => size + Pad * 2 + 4;
    double PlateTop => Height - Bottom - PlateHeight;
    double IconBottom => Height - Bottom - Pad - 4;

    /// <summary>底板在螢幕上的範圍（DIP）。</summary>
    Rect Plate => new(Left + left, Top + PlateTop, Math.Max(0, right - left), PlateHeight + Bottom);

    // ───── 狀態更新 ─────

    void Tick()
    {
        if (tick++ % 5 == 0)
        {
            Place();
            UpdateLook();
            SyncWindows();
            UpdateWidgets();
            if (settings.HideTaskbar && !Shell.TrayPanelOpen) Shell.HideTaskbar();
        }
        if (settings.BoxesOn && boxes == null) boxes = new(settings, new WindowInteropHelper(this).Handle, glass, dark, screen, dpi);
        boxes?.KeepOnDesktop();
        if (tick % 20 == 3) { boxes?.Refresh(); Weather.Update(settings.City); Updater.Daily(settings); } // 每 2 秒
        if (tick % 80 == 2 && !hidden) foreach (var item in items) NextPhoto(item); // 每 8 秒
        UpdateHidden();
        UpdateWindowPreview();
        if (Shell.Cursor() is var p && PlateContains(ToLocal(p)) != inside) Wake();
    }

    void Place()
    {
        (var full, var work, dpi) = Shell.DockScreen();
        double bottom = work.Bottom;
        if (settings.ReserveSpace) bottom = space.Reserve(Math.Round((settled.Size + Pad * 2 + 4 + Bottom * 2) * dpi)).Bottom;
        else space.Release();
        full.Scale(1 / dpi, 1 / dpi);
        screen = full;
        bar?.Place(dpi);
        double height = (items.Any(i => PreviewPath(i) != null) ? 410 : 230) + Math.Max(0, settled.Size - 54) * Zoom; // 有照片或影片才預留大預覽的空間
        var place = new Rect(full.Left, bottom / dpi - height, full.Width, height);
        if (Shell.Place(this, place, dpi)) Wake();
    }

    void UpdateLook()
    {
        if (settled != (BaseSize, settings.Transparency) && Mouse.LeftButton == MouseButtonState.Released)
        {
            settled = (BaseSize, settings.Transparency);
            settings.Save();
            foreach (var item in items) item.Tile = null;
            Wake();
        }
        var wallpaper = Shell.Wallpaper();
        var key = $"{wallpaper}|{(File.Exists(wallpaper) ? File.GetLastWriteTimeUtc(wallpaper) : default)}|{Shell.DarkMode}|{screen}|{dpi}";
        if (key == lookKey) return;
        lookKey = key;
        dark = Shell.DarkMode;
        glass = Look.Glass(wallpaper, screen.Size);
        bar?.ApplyLook(glass, dark, screen);
        boxes?.ApplyLook(glass, dark, screen, dpi);
        foreach (var item in items) item.Tile = null; // DPI 可能改變，重新產生
        Wake();
    }

    void SyncWindows()
    {
        var windowList = Shell.Windows();
        boxes?.KeepBelow(windowList.Select(w => w.Hwnd));
        var plate = Plate;
        plate.Scale(dpi, dpi);
        covered = !settings.ReserveSpace && windowList.Any(w => Shell.Bounds(w.Hwnd).IntersectsWith(plate));

        var groups = windowList.ToLookup(w => w.Id, w => w.Hwnd, StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            var windows = groups[item.Id].ToList();
            if (windows.Count > 0 != item.Windows.Count > 0) Wake();
            item.Windows = windows;
            if (item.Alert && (windows.Count == 0 || windows.Contains(Shell.GetForegroundWindow()))) { item.Alert = false; Wake(); }
        }
        foreach (var group in groups)
            if (!items.Any(i => i.Id.Equals(group.Key, StringComparison.OrdinalIgnoreCase)))
            {
                items.Add(new(group.Key, false) { Windows = [.. group] });
                Wake();
            }
    }

    void Flashed(nint hwnd)
    {
        if (items.Find(i => i.Windows.Contains(hwnd)) is not { Alert: false } item) return;
        item.Alert = true;
        Jump(item);
    }

    void Jump(Item item)
    {
        if (!settings.ReduceMotion) item.BounceTime = 0;
        Wake();
    }

    void UpdateWidgets()
    {
        foreach (var item in items)
        {
            if (item.Id == Widgets.Music && tick % 20 == 1) Player.Update(); // 每 2 秒
            var key = Widgets.Key(item.Id);
            if (key == item.Key) continue;
            (item.Key, item.Tile) = (key, null);
            Wake();
        }
    }

    void UpdateHidden()
    {
        var cursor = Shell.Cursor();
        cursor = new(cursor.X / dpi, cursor.Y / dpi);
        var plate = Plate;
        bool fullscreen = Shell.IsFullscreen();
        UpdateMenuBar(fullscreen);
        // 碰到螢幕最底邊才叫出；叫出後，經過工作列移向 Dock 時不會縮回去
        bool atEdge = cursor.Y >= (hidden ? screen.Bottom : Top + Height) - 2 && cursor.Y <= screen.Bottom && cursor.X >= plate.Left && cursor.X <= plate.Right;
        bool wanted = atEdge && !fullscreen || !hidden && (inside || dragged != null || menuOpen);
        bool hide = !wanted && (fullscreen || covered);
        if (hide == hidden) return;
        hidden = hide;
        if (hidden) player?.Pause(); else player?.Play();
        Wake();
    }

    // ───── 動畫 ─────

    void Wake()
    {
        if (animating) return;
        animating = true;
        lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += Frame;
    }

    void Frame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == lastFrame) return;
        double dt = lastFrame == TimeSpan.Zero ? 0.016 : Math.Min((now - lastFrame).TotalSeconds, 0.05);
        lastFrame = now;

        bool moving = false;
        double Ease(double value, double target, double speed)
        {
            if (settings.ReduceMotion) return target;
            value += (target - value) * (1 - Math.Exp(-speed * dt));
            if (Math.Abs(target - value) < 0.002) return target;
            moving = true;
            return value;
        }

        if (!menuOpen)
        {
            var p = ToLocal(Shell.Cursor());
            inside = dragged != null || PlateContains(p);
            if (inside) mouse = p;
        }
        zoom = Ease(zoom, inside && dragged == null ? 1 : 0, 16);
        slide = Ease(slide, hidden ? 1 : 0, 11);
        foreach (var item in items)
        {
            item.Tile ??= MakeTile(item.Photo ?? item.Id, item.Name);
            item.Fade = Ease(item.Fade, 1, 5);
            if (item.Fade == 1) item.OldTile = null;
            item.Show = Ease(item.Show, item.Alive && !(item == dragged && DraggedOut) ? 1 : 0, 13); // 拖出去時，其他圖示先補上空位
            item.Shift = Ease(item.Shift, 0, 15);
            if (item.BounceTime < 0) continue;
            moving = true;
            double before = Math.Floor(item.BounceTime / Bounce);
            item.BounceTime += dt;
            bool landed = Math.Floor(item.BounceTime / Bounce) > before;
            if (landed && (item.Windows.Count > 0 || before >= (item.Id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? 4 : 1))) item.BounceTime = -1; // 視窗出現後，落地才停
        }
        items.RemoveAll(i => !i.Alive && i.Show == 0 && i != dragged);

        UpdateGhost();
        Arrange();
        hover = inside && dragged == null ? items.FirstOrDefault(i => Math.Abs(mouse.X - i.X) <= (i.Size + Gap) / 2) : null;
        UpdatePreview();
        previewShow = preview == null ? 0 : Ease(previewShow, 1, 14);
        InvalidateVisual();

        if (moving) return; // 滑鼠再移動時會由 OnMouseMove 喚醒
        CompositionTarget.Rendering -= Frame;
        animating = false;
    }

    /// <summary>魚眼排版：以「滑鼠下的點不動」為錨點，所以放大時圖示不會從游標下溜走。</summary>
    void Arrange()
    {
        double count = items.Sum(i => i.Show);
        size = Math.Min(BaseSize, (Width * 0.92 - Divider) / Math.Max(1, count) - Gap);
        int divider = items.FindIndex(i => !i.Pinned);
        double dividerShow = divider > 0 ? items.Skip(divider).Max(i => i.Show) : 0;

        double Lead(int i) => i == divider ? Divider * dividerShow : 0;
        double baseWidth = count * (size + Gap) + Divider * dividerShow, baseLeft = (Width - baseWidth) / 2;
        double focus = Math.Clamp(mouse.X - baseLeft, 0, baseWidth), anchor = 0, flat = 0, x = 0;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            double flatSlot = Lead(i) + (size + Gap) * item.Show;
            double distance = Math.Abs(mouse.X - (baseLeft + flat + Lead(i) + (size + Gap) * item.Show / 2)) / (size * Reach);
            double wave = distance < 1 ? (1 + Math.Cos(Math.PI * distance)) / 2 : 0;
            item.Size = size * (1 + (Magnify - 1) * wave * zoom) * item.Show;
            double slot = Lead(i) + item.Size + Gap * item.Show;
            item.X = x + Lead(i) + (slot - Lead(i)) / 2;
            if (focus >= flat) anchor = x + (flatSlot > 0 ? Math.Min(1, (focus - flat) / flatSlot) : 0) * slot;
            if (i == divider) dividerX = x + Lead(i) / 2;
            flat += flatSlot;
            x += slot;
        }
        double origin = baseLeft + focus - anchor;
        foreach (var item in items) item.X += origin;
        dividerX = dividerShow > 0 ? dividerX + origin : -1;
        left = origin - Pad + Gap / 2;
        right = origin + x + Pad - Gap / 2;
    }

    Point ToLocal(Point pixel) => new(pixel.X / dpi - Left, pixel.Y / dpi - Top);

    bool PlateContains(Point p) => !hidden && p.X >= left && p.X <= right && p.Y <= Height
        && p.Y >= (zoom > 0.3 ? Math.Min(PlateTop, IconBottom - size * Magnify) : PlateTop);

    // ───── 照片與影片 ─────

    BitmapSource MakeTile(string id, string name) => Look.TileFor(id, name, (int)(BaseSize * Magnify * dpi / (1 - 2 * Look.Margin)));

    void NextPhoto(Item item)
    {
        if (item.Loading || !settings.Slideshows.Contains(item.Id)) return;
        item.Loading = true;
        Media.Background(() =>
        {
            var photo = Media.NextPhoto(item.Id, item.Photo);
            var tile = photo == null || photo == item.Photo ? null : MakeTile(photo, item.Name);
            Dispatcher.BeginInvoke(() =>
            {
                item.Loading = false;
                if (tile == null || !settings.Slideshows.Contains(item.Id)) return;
                (item.OldTile, item.Tile, item.Photo, item.Fade) = (item.Tile, tile, photo, 0);
                Wake();
            });
        });
    }

    void SetSlideshow(Item item, bool on)
    {
        settings.Slideshows.Remove(item.Id);
        if (on) settings.Slideshows.Add(item.Id);
        else (item.Tile, item.Photo) = (null, null);
        settings.Save();
        NextPhoto(item);
        Wake();
    }

    static string? PreviewPath(Item? item) => item == null ? null : item.Id == Widgets.Music ? Player.Cover == null ? null : "music:" + Player.Title : item.Photo ?? (Media.IsPhoto(item.Id) || Media.IsVideo(item.Id) ? item.Id : null);

    /// <summary>滑鼠移到照片或影片上時，在背景載入大圖；移開就釋放。</summary>
    void UpdatePreview()
    {
        var path = launcher == null ? PreviewPath(hover) : null;
        if (hover != previewItem) preview = null; // 同一個資料夾輪播時，保留上一張直到新的載入完成
        previewItem = hover;
        if (path == previewPath) return;
        previewPath = path;
        if (path == null) { preview = null; return; }
        if (previewItem!.Id == Widgets.Music) { preview = Player.Cover; return; }
        int pixels = (int)(PreviewWidth * dpi);
        Media.Background(() =>
        {
            var image = Shell.Icon(path, pixels);
            if (image != null) (image = new CachedBitmap(image, BitmapCreateOptions.None, BitmapCacheOption.OnLoad)).Freeze();
            Dispatcher.BeginInvoke(() => { if (path == previewPath) { preview = image; Wake(); } });
        });
    }

    void ToggleVideo(Item item)
    {
        bool stop = playing == item;
        StopVideo();
        if (stop) return;
        playing = item;
        player = new MediaPlayer { IsMuted = true };
        player.MediaOpened += (_, _) => Wake();
        player.MediaEnded += (_, _) => { if (player != null) player.Position = TimeSpan.Zero; }; // 循環播放
        player.MediaFailed += (_, _) => { StopVideo(); Shell.Launch(item.Id); };                 // 不支援的格式改用預設播放器
        player.Open(new Uri(item.Id));
        player.Play();
    }

    /// <summary>從 Dock 上目前的進度接著播。</summary>
    void FloatVideo(Item item)
    {
        var start = playing == item && player != null ? player.Position : TimeSpan.Zero;
        StopVideo();
        floating?.Close();
        var area = Shell.DockScreen().Work;
        area.Scale(1 / dpi, 1 / dpi);
        area.Height = Math.Max(0, Math.Min(area.Bottom, Top + PlateTop) - area.Top); // 不蓋住 Dock
        floating = new(item.Id, start, area, dpi, () => Shell.Launch(item.Id));
        floating.Closed += (sender, _) => { if (floating == sender) floating = null; };
        floating.Show();
    }

    void StopVideo()
    {
        player?.Close();
        (player, playing) = (null, null);
        Wake();
    }

    // ───── 繪製 ─────

    static SolidColorBrush Ink(byte value, double alpha) => new(Color.FromArgb((byte)(alpha * 255), value, value, value));

    protected override void OnRender(DrawingContext dc)
    {
        if (slide >= 1 || items.Count == 0) return;
        dc.PushTransform(new TranslateTransform(0, slide * (PlateHeight + Bottom + 12)));
        dc.PushOpacity(1 - Math.Clamp(settings.Transparency, 0, 1));
        DrawPlate(dc);
        dc.Pop();
        foreach (var item in items) if (item != dragged) DrawItem(dc, item, item.X + item.Shift, IconBottom, 1);
        if (dragged != null) { if (ghost == null) DrawItem(dc, dragged, mouse.X, Math.Min(Height, mouse.Y + size / 2), 1); }
        else if (!menuOpen && windows == null && hover is { BounceTime: < 0 } && zoom > 0.6) DrawLabel(dc, hover);
        dc.Pop();
    }

    void DrawPlate(DrawingContext dc)
    {
        var plate = new Rect(left, PlateTop, Math.Max(1, right - left), PlateHeight);
        double radius = PlateHeight * 0.31;
        for (int i = 7; i > 0; i--) // 柔和陰影
        {
            var r = Rect.Inflate(plate, i, i);
            r.Offset(0, 2);
            dc.DrawRoundedRectangle(Ink(0, 0.022), null, r, radius + i, radius + i);
        }
        if (glass != null) dc.DrawRoundedRectangle(Look.GlassBrush(glass, screen, new(Left + plate.X, Top + plate.Y, plate.Width, plate.Height)), null, plate, radius, radius);
        double alpha = glass == null ? 0.8 : 1;
        var tint = dark
            ? new LinearGradientBrush(Color.FromArgb((byte)(alpha * 105), 44, 44, 52), Color.FromArgb((byte)(alpha * 135), 22, 22, 28), 90)
            : new LinearGradientBrush(Color.FromArgb((byte)(alpha * 125), 255, 255, 255), Color.FromArgb((byte)(alpha * 90), 255, 255, 255), 90);
        dc.DrawRoundedRectangle(tint, new Pen(Ink(0, dark ? 0.45 : 0.16), 1), plate, radius, radius);
        var rim = new LinearGradientBrush(Color.FromArgb((byte)(dark ? 95 : 190), 255, 255, 255), Color.FromArgb((byte)(dark ? 28 : 70), 255, 255, 255), 90);
        dc.DrawRoundedRectangle(null, new Pen(rim, 1), Rect.Inflate(plate, -1, -1), radius - 1, radius - 1);
        if (dividerX > 0)
            dc.DrawRectangle(dark ? Ink(255, 0.28) : Ink(0, 0.2), null, new Rect(dividerX - 0.5, plate.Y + plate.Height * 0.2, 1, plate.Height * 0.6));
    }

    void DrawItem(DrawingContext dc, Item item, double x, double bottom, double opacity)
    {
        if (item.Tile == null || item.Size < 1) return;
        if (item.Windows.Count > 0 && item != dragged)
            dc.DrawEllipse(dark ? Ink(255, 0.85) : Ink(0, 0.65), null, new Point(x, Height - Bottom - 6), 2, 2);
        if (item.BounceTime >= 0) bottom -= Math.Sin(item.BounceTime % Bounce / Bounce * Math.PI) * size * 0.5;

        double s = item.Size, m = s * Look.Margin / (1 - 2 * Look.Margin);
        dc.PushOpacity(opacity * item.Show);
        var area = new Rect(x - s / 2 - m, bottom - s - m, s + 2 * m, s + 2 * m);
        if (item.OldTile != null) dc.DrawImage(item.OldTile, area);
        dc.PushOpacity(item.Fade);
        dc.DrawImage(item.Tile, area);
        dc.Pop();
        if (item == playing && player is { NaturalVideoWidth: > 0 } video)
        {
            double k = s / Math.Min(video.NaturalVideoWidth, video.NaturalVideoHeight), w = video.NaturalVideoWidth * k, h = video.NaturalVideoHeight * k;
            dc.PushClip(Look.Squircle(new Rect(x - s / 2, bottom - s, s, s)));
            dc.DrawVideo(video, new Rect(x - w / 2, bottom - s / 2 - h / 2, w, h));
            dc.Pop();
        }
        if (item.Alert) dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(255, 59, 48)), new Pen(Brushes.White, s * 0.03), new(x + s * 0.42, bottom - s * 0.92), s * 0.13, s * 0.13);
        if (item == pressed && dragged == null || item == dropTarget) dc.DrawGeometry(Ink(0, 0.3), null, Look.Squircle(new Rect(x - s / 2, bottom - s, s, s)));
        dc.Pop();
    }

    /// <summary>圖示上方的名稱；照片和影片則連同大預覽。</summary>
    void DrawLabel(DrawingContext dc, Item item)
    {
        var video = item == playing && player is { NaturalVideoWidth: > 0 } ? player : null;
        double imageWidth = video?.NaturalVideoWidth ?? preview?.PixelWidth ?? 0, imageHeight = video?.NaturalVideoHeight ?? preview?.PixelHeight ?? 0;
        bool large = imageWidth > 0 && launcher == null;
        double k = large ? Math.Min(PreviewWidth / imageWidth, PreviewHeight / imageHeight) : 0;
        (imageWidth, imageHeight) = (imageWidth * k, imageHeight * k);

        var text = Look.Text((item != dropTarget ? Widgets.Label(item.Id) : item.Id == Shell.RecycleBin ? "移到資源回收筒" : $"用「{item.Name}」開啟") ?? (item.Photo == null ? item.Name : Path.GetFileName(item.Photo)), 13, dark ? Brushes.White : Ink(25, 1), dpi);
        text.MaxTextWidth = PreviewWidth;
        text.MaxLineCount = 1;
        text.Trimming = TextTrimming.CharacterEllipsis;
        double w = Math.Max(text.Width + 24, imageWidth + 12), h = text.Height + 11 + (large ? imageHeight + 6 : 0), radius = large ? 15 : h / 2;
        var r = new Rect(Math.Clamp(item.X - w / 2, 4, Math.Max(4, Width - w - 4)), IconBottom - item.Size - h - 12, w, h);
        dc.PushOpacity((zoom - 0.6) / 0.4 * (large && video == null ? previewShow : 1));
        for (int i = 4; i > 0; i--) dc.DrawRoundedRectangle(Ink(0, 0.03), null, Rect.Inflate(r, i, i), radius + i, radius + i);
        dc.DrawRoundedRectangle(dark ? Ink(42, 0.94) : Ink(250, 0.95), new Pen(dark ? Ink(255, 0.18) : Ink(0, 0.1), 1), r, radius, radius);
        if (large)
        {
            var area = new Rect(r.X + (w - imageWidth) / 2, r.Y + 6, imageWidth, imageHeight);
            dc.PushClip(new RectangleGeometry(area, 10, 10));
            if (video != null) dc.DrawVideo(video, area); else dc.DrawImage(preview, area);
            dc.Pop();
        }
        dc.DrawText(text, new Point(r.X + (w - text.Width) / 2, r.Bottom - text.Height - 6));
        dc.Pop();
    }

    // ───── 操作 ─────

    bool DraggedOut => mouse.Y < PlateTop - size * 0.8;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (hover == null) return;
        (pressed, press) = (hover, e.GetPosition(this));
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        Wake();
        if (pressed == null) return;
        var p = e.GetPosition(this);
        if (dragged == null && (p - press).Length < 8) return;
        dragged = pressed;
        mouse = p;
        if (DraggedOut) return;

        int target = items.Count(i => i.Pinned && i != dragged && i.X < p.X);
        if (dragged.Pinned && items.IndexOf(dragged) == target) return;
        var before = items.ToDictionary(i => i, i => i.X + i.Shift);
        items.Remove(dragged);
        items.Insert(target, dragged);
        dragged.Pinned = true; // 拖進釘選區 = 釘選
        Arrange();
        foreach (var item in items) item.Shift = before[item] - item.X;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var (item, wasDragged) = (pressed, dragged != null);
        if (item == null) return;
        if (wasDragged)
        {
            if (DraggedOut && item.Pinned) // 拖出 Dock = 取消釘選
            {
                UpdateGhost();
                if (settings.ReduceMotion) ghost!.Close(); else ghost!.Poof();
                ghost = null;
                item.Show = 0;
                SetPinned(item, false);
            }
            else item.Shift = mouse.X - item.X;
            SavePins();
        }
        else if (hover == item) Click(item);
        ReleaseMouseCapture();
    }

    protected override void OnMouseLeave(MouseEventArgs e) => Wake();

    protected override void OnLostMouseCapture(MouseEventArgs e) { pressed = dragged = null; UpdateGhost(); Wake(); }

    void UpdateGhost()
    {
        if (dragged == null || !DraggedOut) { ghost?.Close(); ghost = null; return; }
        ghost ??= new(dragged.Tile, size, dragged.Pinned, dark, dpi);
        ghost.MoveTo(Left + mouse.X, Top + mouse.Y);
    }

    void Click(Item item)
    {
        (quiet, bool folder) = (item, item.Id == Widgets.Desktop || Directory.Exists(item.Id));
        CloseWindowPreview();
        if (item.Id != Shell.Launcher && !folder) launcher?.Close();
        if (folder) { ToggleLauncher(item.Id, Left + item.X); return; }
        if (Media.IsVideo(item.Id)) { ToggleVideo(item); return; }
        if (item.Windows.Count == 0) { if (Missing(item)) ShowMenu(); else Open(item); return; }
        if (settings.PickWindow && item.Windows.Count > 1) { quiet = null; ShowWindows(item); return; }
        if (!item.Windows.Contains(Shell.GetForegroundWindow())) Shell.Activate(item.Windows[0]);
        else if (item.Windows.Count == 1) Shell.Minimize(item.Windows[0]);
        else Shell.Activate(item.Windows[^1]); // 多個視窗時輪流切換
    }

    void Open(Item item)
    {
        switch (item.Id)
        {
            case Shell.Launcher: ToggleLauncher(item.Id, screen.Left + screen.Width / 2); return;
            case Widgets.Desktop: ToggleLauncher(item.Id, Left + item.X); return;
            case Widgets.Calendar: Shell.OpenCalendar(); return;
            case Widgets.Clock: Shell.Launch("ms-clock:"); return;
            case Widgets.Music: Player.Command(0); return;
            case Widgets.Weather when settings.City == "": AskCity(); return;
            case Widgets.Weather: Shell.Launch("https://www.google.com/search?q=" + Uri.EscapeDataString(settings.City == Weather.Here ? "天氣" : "天氣 " + settings.City)); return;
        }
        if (Shell.Launch(item.Id)) Jump(item);
    }

    /// <summary>釘選的檔案或資料夾已經被移走、刪除，或所在的磁碟沒有接上。</summary>
    static bool Missing(Item item) => Path.IsPathFullyQualified(item.Id) && !Path.Exists(item.Id);

    /// <summary>換成新的位置，順序不變。</summary>
    void Relocate(Item item)
    {
        string? path;
        if (Path.HasExtension(item.Id))
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = $"「{item.Name}」現在在哪裡？", FileName = Path.GetFileName(item.Id), Filter = $"相同類型|*{Path.GetExtension(item.Id)}|所有檔案|*.*" };
            path = dialog.ShowDialog() == true ? Shell.Resolve(dialog.FileName) : null;
        }
        else
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = $"「{item.Name}」資料夾現在在哪裡？" };
            path = dialog.ShowDialog() == true ? dialog.FolderName : null;
        }
        int at = items.IndexOf(item);
        if (path == null || at < 0) return;
        items.RemoveAt(at);
        if (items.Find(i => i.Id.Equals(path, StringComparison.OrdinalIgnoreCase)) is not { } found) items.Insert(at, found = new(path, true));
        else if (!found.Pinned) SetPinned(found, true);
        if (settings.Slideshows.Remove(item.Id)) SetSlideshow(found, true);
        SavePins();
        Wake();
    }

    /// <summary>啟動台，或在 Dock 上方展開資料夾。</summary>
    void ToggleLauncher(string id, double center)
    {
        // 點 Dock 時，它可能已因失去焦點而先關閉；這時再點就是要收起來
        bool close = launcher?.Id == id || closed.Id == id && Environment.TickCount64 - closed.Time < 400;
        launcher?.Close();
        if (close) return;
        var opened = launcher = new Launcher(id, center, glass, dark, screen, Plate, dpi);
        opened.Closed += (_, _) => { closed = (id, Environment.TickCount64); if (launcher == opened) launcher = null; };
        opened.Show();
    }

    void ToggleWidget(string id) => SetPinned(items.Find(i => i.Id == id) ?? new(id, false), !items.Any(i => i.Id == id));

    void AskCity() => Widgets.AskCity(settings);
    public void AddCity(ItemCollection items) => Widgets.AddCity(items, settings);

    // ───── 視窗預覽 ─────

    /// <summary>停留約 0.4 秒後顯示；滑鼠可以移進預覽裡點選。</summary>
    void UpdateWindowPreview()
    {
        var cursor = Shell.Cursor();
        cursor = new(cursor.X / dpi, cursor.Y / dpi);
        if (hover != quiet) quiet = null; // 點過之後，移開再回來才重新顯示
        bool blocked = hidden || menuOpen || dropping || pressed != null || launcher != null;
        var wanted = blocked ? null : windows?.Contains(cursor) == true && hover == null ? windows.Item : hover != null && hover != quiet && hover.Windows.Count > 0 ? hover : null;
        if (wanted == windows?.Item && (wanted == null || wanted.Windows.SequenceEqual(windows!.Windows))) { hoverTicks = 0; return; }
        if (!blocked && ++hoverTicks < (windows == null ? 4 : 2)) return;
        hoverTicks = 0;
        CloseWindowPreview();
        if (wanted?.Windows.Count > 0) ShowWindows(wanted);
    }

    void ShowWindows(Item item)
    {
        windows = new(item, Left + item.X, Top + IconBottom - size * Magnify - 12, screen, dark, dpi, () => { quiet = item; CloseWindowPreview(); });
        windows.Show();
        Wake();
    }

    void CloseWindowPreview()
    {
        windows?.Close();
        windows = null;
        Wake();
    }

    /// <summary>釘選的永遠排在前面，未釘選的在分隔線後。</summary>
    void SetPinned(Item item, bool pinned)
    {
        if (!pinned)
        {
            settings.Slideshows.Remove(item.Id);
            if (playing == item) StopVideo();
        }
        items.Remove(item);
        item.Pinned = pinned;
        items.Insert(pinned ? items.Count(i => i.Pinned) : items.Count, item);
        SavePins();
        Wake();
    }

    void SavePins()
    {
        settings.Pins = [.. items.Where(i => i.Pinned).Select(i => i.Id)];
        settings.Save();
    }

    // ───── 從外面拖檔案進來 ─────

    /// <summary>放在資源回收筒上 = 刪除，放在程式上 = 用它開啟；放在圖示之間或其他圖示上則是釘選（null）。</summary>
    Item? DropTarget(DragEventArgs e)
    {
        if (e.Data.GetDataPresent(Launcher.DragFormat) || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return null;
        var p = e.GetPosition(this);
        var item = items.Find(i => Math.Abs(p.X - i.X) < i.Size * 0.32);
        if (item?.Id == Shell.RecycleBin) return item;
        bool documents = files.All(f => File.Exists(f) && Path.GetExtension(f).ToLowerInvariant() is not (".exe" or ".lnk" or ".url"));
        return documents && item?.Id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true ? item : null;
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        (dropping, dropTarget) = (true, DropTarget(e));
        e.Effects = (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy; // 絕不回報「移動」，否則來源程式會自行刪除檔案
        e.Handled = true;
        Wake();
    }

    protected override void OnDragLeave(DragEventArgs e) { (dropping, dropTarget) = (false, null); Wake(); }

    protected override void OnDrop(DragEventArgs e)
    {
        OnDragOver(e);
        var target = dropTarget;
        (dropping, dropTarget) = (false, null);
        if (target != null)
        {
            var files = (string[])e.Data.GetData(DataFormats.FileDrop); // 原始路徑：丟掉捷徑時只刪捷徑，不會動到原本的程式
            if (target.Id == Shell.RecycleBin) Shell.Recycle(files);
            else if (Shell.Launch(target.Id, string.Join(' ', files.Select(f => $"\"{f}\"")))) Jump(target);
            return;
        }
        foreach (var id in e.Data.GetData(Launcher.DragFormat) is string app ? [app] : Shell.DroppedIds(e.Data))
        {
            var item = items.Find(i => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (item is { Pinned: true }) continue;
            SetPinned(item ??= new(id, true), true);
            if (Media.NextPhoto(id, null) != null) SetSlideshow(item, true); // 有照片的資料夾直接開始輪播
        }
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e) => ShowMenu();

    void ShowMenu()
    {
        var menu = new ContextMenu
        {
            Resources = Menus.Theme(dark),
            PlacementTarget = this,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Top,
            PlacementRectangle = new Rect((hover?.X ?? mouse.X) - 80, IconBottom - (hover?.Size ?? size) + 4, 160, 1),
        };
        var entries = menu.Items;

        if (hover is { } item)
        {
            if (Missing(item))
            {
                entries.Add(Directory.Exists(Path.GetPathRoot(item.Id)) ? "找不到這個項目" : "所在的磁碟沒有接上", () => { }).IsEnabled = false;
                entries.Add("重新指定位置⋯", () => Relocate(item));
            }
            else if (item.Id == Widgets.Music)
            {
                entries.Add(Player.Playing ? "暫停" : "播放", () => Player.Command(0));
                entries.Add("上一首", () => Player.Command(-1));
                entries.Add("下一首", () => Player.Command(1));
            }
            else entries.Add(item.Windows.Count > 0 ? "開啟新視窗" : "開啟", () => Open(item));
            if (item.Id == Widgets.Desktop)
            {
                entries.Add("開啟桌面資料夾", () => Shell.Launch(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)));
                AddDesktop(entries);
            }
            if (item.Id == Widgets.Weather) Widgets.AddCity(entries, settings);
            if (Media.IsVideo(item.Id))
            {
                entries.Add(playing == item ? "停止播放" : "在 Dock 上播放", () => ToggleVideo(item));
                entries.Add("浮動播放", () => FloatVideo(item));
                if (playing == item && player is { } video) entries.Add("播放聲音", () => video.IsMuted = !video.IsMuted, !video.IsMuted);
            }
            bool slideshow = settings.Slideshows.Contains(item.Id);
            if (item.Photo is { } photo) entries.Add("開啟這張照片", () => Shell.Launch(photo));
            if (slideshow || Media.NextPhoto(item.Id, null) != null) entries.Add("輪播照片", () => SetSlideshow(item, !slideshow), slideshow);
            if (item.Id == Shell.RecycleBin)
            {
                long count = Shell.RecycleBinCount();
                entries.Add(count > 0 ? $"清空資源回收筒（{count} 個項目）⋯" : "資源回收筒是空的", Shell.EmptyRecycleBin).IsEnabled = count > 0;
            }
            entries.Add(item.Pinned ? "從 Dock 移除" : "保留在 Dock", () => SetPinned(item, !item.Pinned));
            if (item.Windows.Count > 0) entries.Add("關閉所有視窗", () => item.Windows.ForEach(Shell.Close));
            entries.Add(new Separator());
        }
        if (hover == null || hover.Id == Shell.Launcher || Widgets.Name(hover.Id) != null)
        {
            foreach (var (id, name) in Widgets.All) entries.Add("顯示" + name, () => ToggleWidget(id), items.Any(i => i.Id == id));
            entries.Add(new Separator());
        }
        entries.Add("工作管理員", () => Shell.Launch("taskmgr.exe"));
        AddSettings(entries);

        menu.Closed += (_, _) => { menuOpen = false; Wake(); };
        menuOpen = true;
        Shell.SetForegroundWindow(new WindowInteropHelper(this).Handle); // 否則點選單外面時不會關閉
        menu.IsOpen = true;
    }

    /// <summary>「桌面疊放」圖示與頂部「桌面」選單共用。</summary>
    public void AddDesktop(ItemCollection entries)
    {
        entries.Add("桌面格子", ToggleBoxes, settings.BoxesOn);
        if (boxes is { } on)
        {
            entries.Add("顯示外接裝置", () => on.DrivesOn = !on.DrivesOn, on.DrivesOn);
            entries.Add("新增資料夾格子⋯", on.AddFolder);
            foreach (var (id, name, _, _) in DeskWidgets.All) entries.Add($"新增{name}", () => on.AddWidget(id));
            entries.Add(new Separator());
        }
        entries.Add("一鍵整理桌面⋯", () => Tidy.Start(settings.Pins!));
        if (Tidy.CanUndo) entries.Add("復原上次整理", Tidy.StartUndo);
        bool icons = Shell.DesktopIcons;
        entries.Add("隱藏桌面圖示", () =>
        {
            Shell.ToggleDesktopIcons();
            if (settings.BoxesOn) { settings.BoxesHideIcons = icons; settings.Save(); }
        }, !icons);
    }

    void ToggleBoxes()
    {
        settings.BoxesOn = !settings.BoxesOn;
        if (settings.BoxesOn) settings.BoxesHideIcons = Shell.DesktopIcons; // 原本就隱藏的話，關閉格子時不要動它
        settings.Save();
        if (!settings.BoxesOn) { boxes?.Close(); boxes = null; }
    }

    void UseScreen(string id)
    {
        settings.Screen = id;
        settings.Save();
        Shell.UseScreen(id);
        launcher?.Close();
        CloseWindowPreview();
        Place();
        UpdateLook();
    }

    /// <summary>Dock 右鍵選單與頂部系統選單共用。</summary>
    public void AddSettings(ItemCollection entries)
    {
        entries.AddSlider("大小", 36, 88, BaseSize, value => { settings.DockSize = value; Wake(); });
        entries.AddSlider("透明度", 0, 1, settings.Transparency, value => { settings.Transparency = value; Wake(); });
        entries.Add("視窗不擋住 Dock", () => { settings.ReserveSpace = !settings.ReserveSpace; settings.Save(); }, settings.ReserveSpace);
        var monitors = Shell.Monitors();
        if (monitors.Count > 1 || settings.Screen != "")
        {
            entries.Add("跟隨主要螢幕", () => UseScreen(""), settings.Screen == "");
            foreach (var (handle, id, name) in monitors) entries.Add("顯示在 " + name, () => UseScreen(id), settings.Screen != "" && handle == Shell.DockMonitor);
        }
        var more = entries.Add("更多設定  ›", () => { }).Items;
        more.Add("點圖示時列出視窗", () => { settings.PickWindow = !settings.PickWindow; settings.Save(); }, settings.PickWindow);
        more.Add("減少動態效果", () =>
        {
            settings.ReduceMotion = !settings.ReduceMotion;
            settings.Save();
            foreach (var item in items) (item.Tile, item.BounceTime) = (null, -1); // 圖示大小改變，重新產生
            Wake();
        }, settings.ReduceMotion);
        more.Add($"啟動台快速鍵（{(settings.LauncherKey == "" ? "停用" : settings.LauncherKey + (hotkey.Works ? "" : "，已被其他程式使用"))}）⋯", () =>
        {
            settings.LauncherKey = hotkey.Ask() ?? settings.LauncherKey;
            settings.Save();
            hotkey.Set(settings.LauncherKey);
            if (settings.LauncherKey != "" && !hotkey.Works) MessageBox.Show($"{settings.LauncherKey} 已被其他程式使用，請換一組。", "MiniDock");
        });
        more.Add("備份與還原⋯", () => { boxes?.Refresh(); Backup.Show(settings); }); // 先存下剛打的便利貼
        more.Add("自動檢查更新", () => { settings.AutoUpdate = !settings.AutoUpdate; settings.Save(); }, settings.AutoUpdate);
        more.Add("頂部選單列", () => { settings.MenuBar = !settings.MenuBar; settings.Save(); }, settings.MenuBar);
        if (bar != null) more.Add("選單列要顯示的項目⋯", () => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => bar?.ChooseItems()));
        more.Add("隱藏 Windows 工作列", ToggleTaskbar, settings.HideTaskbar);
        entries.Add($"檢查更新（目前 v{Updater.Current}）", () => Updater.Check(settings, true));
        entries.Add("開機時啟動", () => Shell.RunAtStartup = !Shell.RunAtStartup, Shell.RunAtStartup);
        entries.Add("結束 MiniDock", Close);
    }

    void UpdateMenuBar(bool fullscreen)
    {
        if (settings.MenuBar && bar == null)
        {
            bar = new MenuBar(this, settings);
            bar.ApplyLook(glass, dark, screen);
            bar.Show();
            bar.Place(dpi);
        }
        else if (!settings.MenuBar && bar != null)
        {
            bar.Close();
            bar = null;
        }
        bar?.Update(fullscreen);
    }

    void ToggleTaskbar()
    {
        settings.HideTaskbar = !settings.HideTaskbar;
        if (settings.HideTaskbar) settings.TaskbarWasAutoHide = Shell.TaskbarAutoHide;
        else Shell.ShowTaskbar(settings.TaskbarWasAutoHide);
        settings.Save();
    }
}
