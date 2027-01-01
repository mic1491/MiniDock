using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace MiniDock;

/// <summary>桌面小工具的內容。外框、移動、縮放與記住位置都沿用桌面格子；行程與便利貼的文字存在 Box.Text。</summary>
static partial class DeskWidgets
{
    public const string Prefix = "widget:", Clock = Prefix + "clock", Weather = Prefix + "weather", Sun = Prefix + "sun", Month = Prefix + "month", Plan = Prefix + "plan", Note = Prefix + "note:";
    public static readonly (string Id, string Name, double Width, double Height)[] All =
        [(Clock, "時鐘", 170, 170), (Weather, "天氣", 340, 170), (Sun, "日出日落", 170, 170), (Month, "月曆", 290, 288), (Plan, "行程", 290, 220), (Note, "便利貼", 240, 220)];

    /// <summary>整張都是畫面、沒有標題列的小工具；縮放時維持比例。</summary>
    public static bool IsCard(string id) => id is Clock or Weather or Sun;
    public static string Key(string id, bool dark) => id == Clock ? $"{DateTime.Now:g}{dark}" : $"{MiniDock.Weather.Updated}{MiniDock.Weather.Label}{MiniDock.Weather.Now:g}";
    public static bool IsText(string id) => id == Plan || id.StartsWith(Note);
    public static string Name(string id) => All.First(w => id.StartsWith(w.Id)).Name;

    [GeneratedRegex(@"^\s*(?:(\d{4})/)?(\d{1,2})/(\d{1,2})(?!\d)")] private static partial Regex DatePattern();

    /// <summary>行程中屬於這一天的行；沒寫年份的每年都算。</summary>
    static IEnumerable<string> On(string plan, DateTime day) => plan.Split('\n').Where(line => DatePattern().Match(line) is { Success: true } m
        && (!m.Groups[1].Success || int.Parse(m.Groups[1].Value) == day.Year) && int.Parse(m.Groups[2].Value) == day.Month && int.Parse(m.Groups[3].Value) == day.Day).Select(line => line.Trim());

    public static TextBox Editor(Box box) => new()
    {
        Text = box.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 14, Background = Brushes.Transparent, BorderThickness = new(0), Margin = new(4, 0, 4, 0),
        VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, ToolTip = box.Id == Plan ? "一行一件事，用日期開頭，例如：1/5 14:00 看牙醫" : null,
    };

    static UIElement Docked(UIElement element, Dock dock) { DockPanel.SetDock(element, dock); return element; }

    /// <summary>有行程的日子下面有小點；點日期就在行程加一行。</summary>
    public static UIElement MonthGrid(DateTime month, string plan, Action<int> move, Action<DateTime> pick)
    {
        var first = new DateTime(month.Year, month.Month, 1);
        var head = new DockPanel { Margin = new(4, 0, 4, 4) };
        TextBlock Button(string text, int step, Dock dock)
        {
            var button = new TextBlock { Text = text, FontSize = 16, Padding = new(8, 0, 8, 2), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            button.MouseLeftButtonUp += (_, _) => move(step);
            return (TextBlock)Docked(button, dock);
        }
        var title = Button(first.ToString("yyyy年M月"), 0, Dock.Left); // 點標題回到本月
        (title.FontSize, title.FontWeight, title.Padding) = (14, FontWeights.SemiBold, new(4, 0, 4, 2));
        head.Children.Add(title);
        head.Children.Add(Button("›", 1, Dock.Right));
        head.Children.Add(Button("‹", -1, Dock.Right));
        head.Children.Add(new Border());

        var days = new UniformGrid { Columns = 7 };
        foreach (var name in "日一二三四五六") days.Children.Add(new TextBlock { Text = name.ToString(), Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        for (int i = 0; i < 42; i++)
        {
            var day = first.AddDays(i - (int)first.DayOfWeek);
            var events = On(plan, day).ToList();
            var cell = new Grid { Background = Brushes.Transparent, Opacity = day.Month == first.Month ? 1 : 0.35, ToolTip = events.Count > 0 ? string.Join('\n', events) : null, Cursor = Cursors.Hand };
            bool today = day == DateTime.Today;
            if (today) cell.Children.Add(new Border { Width = 26, Height = 26, CornerRadius = new(13), Background = new SolidColorBrush(Color.FromRgb(255, 59, 48)) });
            var number = new TextBlock { Text = day.Day.ToString(CultureInfo.InvariantCulture), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            if (today) number.Foreground = Brushes.White;
            cell.Children.Add(number);
            if (events.Count > 0) cell.Children.Add(new Border { Width = 5, Height = 5, CornerRadius = new(2.5), Background = new SolidColorBrush(Color.FromRgb(10, 132, 255)), VerticalAlignment = VerticalAlignment.Bottom });
            cell.MouseLeftButtonUp += (_, _) => pick(day);
            days.Children.Add(cell);
        }
        return new DockPanel { Children = { Docked(head, Dock.Top), days } };
    }

    /// <summary>以設計尺寸畫圖，再跟著視窗等比例縮放。</summary>
    public class Card(string id, bool dark) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc)
        {
            var (_, _, w, h) = All.First(a => a.Id == id);
            dc.PushTransform(new ScaleTransform(ActualWidth / w, ActualHeight / h));
            dc.PushClip(new RectangleGeometry(new(0, 0, w, h), 20, 20));
            if (id == Clock) DrawClock(dc, dark);
            else if (MiniDock.Weather.Place == "")
            {
                dc.DrawRectangle(Widgets.Sky(0, id == Weather), null, new(0, 0, w, h));
                Text(dc, MiniDock.Weather.Label == "點一下設定城市" ? "按兩下設定城市" : MiniDock.Weather.Label, 14, Brushes.White, w / 2, h / 2 - 9, 0.5);
            }
            else if (id == Weather) DrawWeather(dc);
            else DrawSun(dc);
        }
    }

    /// <summary>align：0 = 靠左，0.5 = 置中，1 = 靠右。</summary>
    static void Text(DrawingContext dc, string text, double size, Brush brush, double x, double y, double align = 0, FontWeight? weight = null)
    {
        var t = Look.Text(text, size, brush, 1);
        t.SetFontWeight(weight ?? FontWeights.Medium);
        dc.DrawText(t, new(x - t.Width * align, y));
    }

    static readonly Brush Dim = new SolidColorBrush(Color.FromArgb(190, 255, 255, 255));

    static void DrawClock(DrawingContext dc, bool dark)
    {
        Brush ink = dark ? Brushes.White : Brushes.Black;
        dc.DrawRectangle(new SolidColorBrush(Widgets.Rgb(dark ? 0x1C1C1Eu : 0xE8E8EDu)), null, new(0, 0, 170, 170));
        dc.DrawEllipse(new SolidColorBrush(Widgets.Rgb(dark ? 0x2C2C2Eu : 0xFFFFFFu)), null, new(85, 85), 75, 75);
        Point At(double turn, double r) => new(85 + r * Math.Sin(turn * 2 * Math.PI), 85 - r * Math.Cos(turn * 2 * Math.PI));
        var faint = new Pen(new SolidColorBrush(Color.FromArgb(110, 128, 128, 128)), 1);
        for (int i = 0; i < 60; i++) dc.DrawLine(i % 5 == 0 ? new Pen(ink, 1.6) : faint, At(i / 60.0, 72), At(i / 60.0, 68));
        for (int i = 1; i <= 12; i++) { var p = At(i / 12.0, 57); Text(dc, i.ToString(), 14, ink, p.X, p.Y - 9.5, 0.5, FontWeights.SemiBold); }
        var now = DateTime.Now;
        void Hand(double turn, double length)
        {
            dc.DrawLine(Widgets.Round(ink, 2.2), new(85, 85), At(turn, length));
            dc.DrawLine(Widgets.Round(ink, 5.5), At(turn, 13), At(turn, length)); // 靠中心細、外側粗，和 macOS 的指針一樣
        }
        Hand((now.Hour % 12 + now.Minute / 60.0) / 12, 38);
        Hand(now.Minute / 60.0, 62);
        dc.DrawEllipse(new SolidColorBrush(Widgets.Rgb(0xFF9500)), null, new(85, 85), 3.6, 3.6);
    }

    static void DrawWeather(DrawingContext dc)
    {
        void Icon(int code, bool day, double x, double y, double scale)
        {
            dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, x - 128 * scale, y - 86 * scale));
            Widgets.DrawSky(dc, code, day);
            dc.Pop();
        }
        dc.DrawRectangle(Widgets.Sky(MiniDock.Weather.Code, MiniDock.Weather.Day), null, new(0, 0, 340, 170));
        Text(dc, MiniDock.Weather.Place, 15, Brushes.White, 16, 12, 0, FontWeights.SemiBold);
        Text(dc, $"{MiniDock.Weather.Temperature:0}°", 42, Brushes.White, 15, 28, 0, FontWeights.Light);
        Icon(MiniDock.Weather.Code, MiniDock.Weather.Day, 308, 26, 0.2);
        Text(dc, MiniDock.Weather.Describe(MiniDock.Weather.Code), 13, Brushes.White, 324, 42, 1, FontWeights.SemiBold);
        Text(dc, $"最高 {MiniDock.Weather.High:0}°　最低 {MiniDock.Weather.Low:0}°", 12, Brushes.White, 324, 60, 1);
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), 1), new(16, 88), new(324, 88));
        double x = 40;
        foreach (var hour in MiniDock.Weather.Hours.Where(h => h.Time > MiniDock.Weather.Now).Take(6))
        {
            Text(dc, hour.Time.ToString("%H時"), 12, Dim, x, 96, 0.5);
            Icon(hour.Code, hour.Day, x, 126, 0.17);
            Text(dc, $"{hour.Temperature:0}°", 14, Brushes.White, x, 143, 0.5, FontWeights.SemiBold);
            x += 52;
        }
    }

    /// <summary>曲線是一整天的太陽高度，橫線是地平線。</summary>
    static void DrawSun(DrawingContext dc)
    {
        var (now, rise, set) = (MiniDock.Weather.Now, MiniDock.Weather.Sunrise.TimeOfDay, MiniDock.Weather.Sunset.TimeOfDay);
        bool day = now.TimeOfDay >= rise && now.TimeOfDay < set;
        var (next, later, name, other) = day ? (set, rise, "日落", "日出") : (rise, set, "日出", "日落");
        dc.DrawRectangle(day ? Widgets.Fade(0x3E7BC8, 0xF0A36B) : Widgets.Fade(0x0D1433, 0x3A3F73), null, new(0, 0, 170, 170));
        Text(dc, name, 13, Dim, 16, 13, 0, FontWeights.SemiBold);
        Text(dc, next.ToString(@"h\:mm"), 32, Brushes.White, 15, 27, 0, FontWeights.Light);
        double noon = (rise + set).TotalHours / 2;
        Point At(double hour) => new(hour / 24 * 170, 108 - 24 * Math.Cos((hour - noon) / 24 * 2 * Math.PI));
        double horizon = At(rise.TotalHours).Y;
        var curve = new PolyLineSegment(Enumerable.Range(1, 48).Select(i => At(i / 2.0)), true);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), 3), new PathGeometry([new PathFigure(At(0), [curve], false)]));
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), 1), new(0, horizon), new(170, horizon));
        var sun = At(now.TimeOfDay.TotalHours);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), null, sun, 11, 11);
        dc.DrawEllipse(day ? Brushes.White : Dim, null, sun, 6, 6);
        Text(dc, $"{other}：{later:h\\:mm}", 12, Brushes.White, 16, 145);
    }
}
