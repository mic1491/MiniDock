using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace MiniDock;

/// <summary>外觀素材：圖示與毛玻璃都預先算成點陣圖，動畫時只需縮放貼圖。</summary>
static class Look
{
    /// <summary>圖示四周留給陰影的比例。</summary>
    public const double Margin = 0.14;

    public static readonly FontFamily Font = new("Segoe UI Variable Text, Segoe UI, Microsoft JhengHei UI");

    /// <summary>連續曲率圓角方形（superellipse），比一般圓角更柔和。</summary>
    public static Geometry Squircle(Rect r)
    {
        var points = Enumerable.Range(0, 120).Select(i =>
        {
            double t = i * Math.PI / 60, c = Math.Cos(t), s = Math.Sin(t);
            return new Point(r.X + r.Width / 2 * (1 + Math.Sign(c) * Math.Pow(Math.Abs(c), 0.4)),
                             r.Y + r.Height / 2 * (1 + Math.Sign(s) * Math.Pow(Math.Abs(s), 0.4)));
        }).ToList();
        var g = new StreamGeometry();
        using (var c = g.Open()) { c.BeginFigure(points[0], true, true); c.PolyLineTo(points, true, true); }
        g.Freeze();
        return g;
    }

    /// <summary>把大小形狀不一的 Windows 圖示統一成圓角方磚：方形圖示直接裁切，其他置於白底。</summary>
    public static BitmapSource Tile(BitmapSource? icon, string name, int size)
    {
        double m = size * Margin;
        var box = new Rect(m, m, size - 2 * m, size - 2 * m);
        var shape = Squircle(box);
        var visual = new DrawingVisual
        {
            Effect = new DropShadowEffect { BlurRadius = size * 0.09, ShadowDepth = size * 0.03, Direction = 270, Opacity = 0.38 }
        };
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
        {
            var (trimmed, square) = Trim(icon);
            if (!square) dc.DrawGeometry(new LinearGradientBrush(Colors.White, Color.FromRgb(226, 230, 238), 90), null, shape);
            if (trimmed != null)
            {
                double k = (square ? 1 : 0.72) * box.Width / Math.Max(trimmed.PixelWidth, trimmed.PixelHeight);
                double w = square ? box.Width : trimmed.PixelWidth * k, h = square ? box.Height : trimmed.PixelHeight * k;
                dc.PushClip(shape);
                dc.DrawImage(trimmed, new Rect((size - w) / 2, (size - h) / 2, w, h));
                dc.Pop();
            }
            else
            {
                var text = Text(name.Length > 0 ? name[..1].ToUpper() : "?", box.Height * 0.55, Brushes.SlateGray, 1);
                dc.DrawText(text, new Point((size - text.Width) / 2, (size - text.Height) / 2));
            }
            // 上緣的細微反光
            dc.DrawGeometry(null, new Pen(new LinearGradientBrush(Color.FromArgb(130, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90), size * 0.008), shape);
        }
        return Render(visual, size, size);
    }

    /// <summary>取中央的正方形，讓照片填滿整個圖示。</summary>
    public static BitmapSource? Square(BitmapSource? image)
    {
        if (image == null) return null;
        int w = image.PixelWidth, h = image.PixelHeight, n = Math.Min(w, h);
        return new CroppedBitmap(image, new Int32Rect((w - n) / 2, (h - n) / 2, n, n));
    }

    /// <summary>任何項目的圖示：照片與影片填滿，小工具自行繪製。</summary>
    public static BitmapSource TileFor(string id, string name, int size)
    {
        if (Widgets.Name(id) != null) return Tile(Widgets.Draw(id), name, size);
        var icon = id == Shell.Launcher ? AppGrid() : Shell.Icon(id);
        return Tile(Media.IsPhoto(id) || Media.IsVideo(id) ? Square(icon) : icon, name, size);
    }

    /// <summary>「應用程式」圖示：九宮格。</summary>
    public static BitmapSource AppGrid()
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            for (int i = 0; i < 9; i++)
            {
                var color = (Color)ColorConverter.ConvertFromString("#FF5F57 #FF9F0A #FFD60A #30D158 #40C8E0 #0A84FF #5E5CE6 #BF5AF2 #FF375F".Split(' ')[i]);
                dc.DrawRoundedRectangle(new SolidColorBrush(color), null, new Rect(i % 3 * 90, i / 3 * 90, 76, 76), 20, 20);
            }
        return Render(visual, 256, 256);
    }

    /// <summary>裁掉透明邊，並判斷是否本來就是滿版方形圖示。</summary>
    static (BitmapSource? Image, bool Square) Trim(BitmapSource? icon)
    {
        if (icon == null) return (null, false);
        int w = icon.PixelWidth, h = icon.PixelHeight, left = w, top = h, right = -1, bottom = -1, solid = 0;
        var px = new byte[w * h * 4];
        icon.CopyPixels(px, w * 4, 0);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                byte a = px[(y * w + x) * 4 + 3];
                if (a > 200) solid++;
                if (a <= 24) continue;
                left = Math.Min(left, x); right = Math.Max(right, x);
                top = Math.Min(top, y); bottom = Math.Max(bottom, y);
            }
        if (right < 0) return (null, false);
        var r = new Int32Rect(left, top, right - left + 1, bottom - top + 1);
        double aspect = (double)r.Width / r.Height;
        return (new CroppedBitmap(icon, r), solid > 0.88 * r.Width * r.Height && aspect is > 0.95 and < 1.05);
    }

    /// <summary>模糊並提高飽和度的桌布，作為 Dock 的玻璃底（與 Windows 11 Mica 同樣的概念）。</summary>
    public static BitmapSource? Glass(string wallpaper, Size screen)
    {
        try
        {
            var image = new BitmapImage();
            using (var stream = File.OpenRead(wallpaper))
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 480;
                image.StreamSource = stream;
                image.EndInit();
            }
            int w = 480, h = (int)(480 * screen.Height / screen.Width);
            var visual = new DrawingVisual { Effect = new BlurEffect { Radius = 26 } };
            using (var dc = visual.RenderOpen())
                dc.DrawRectangle(new ImageBrush(image) { Stretch = Stretch.UniformToFill }, null, new Rect(-30, -30, w + 60, h + 60));
            var result = Render(visual, w, h);
            var px = new byte[w * h * 4];
            result.CopyPixels(px, w * 4, 0);
            for (int i = 0; i < px.Length; i += 4)
            {
                double gray = 0.11 * px[i] + 0.59 * px[i + 1] + 0.3 * px[i + 2];
                for (int c = 0; c < 3; c++) px[i + c] = (byte)Math.Clamp(gray + (px[i + c] - gray) * 1.5, 0, 255);
                px[i + 3] = 255;
            }
            result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4);
            result.Freeze();
            return result;
        }
        catch { return null; } // 純色桌布或讀不到檔案 → 改用純色玻璃
    }

    /// <summary>取桌布中 area 正後方的那一塊，看起來就像真的透光。</summary>
    public static Brush GlassBrush(BitmapSource? glass, Rect screen, Rect area)
    {
        if (glass == null) return Brushes.Gray;
        double k = glass.PixelWidth / screen.Width;
        return new ImageBrush(glass)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect((area.X - screen.X) * k, (area.Y - screen.Y) * k, area.Width * k, area.Height * k),
            Stretch = Stretch.Fill,
        };
    }

    public static FormattedText Text(string text, double size, Brush brush, double dpi) =>
        new(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(Font, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal), size, brush, dpi)
        { MaxTextWidth = 320, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };

    public static BitmapSource Render(Visual visual, int w, int h)
    {
        var target = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }
}
