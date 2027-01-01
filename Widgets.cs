using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Devices.Geolocation;
using Windows.Media.Control;

namespace MiniDock;

/// <summary>會更新的圖示：日曆、時鐘、天氣、音樂。只有內容改變時才重畫。</summary>
static class Widgets
{
    public const string Calendar = "minidock:calendar", Clock = "minidock:clock", Weather = "minidock:weather", Music = "minidock:music", Desktop = "minidock:desktop";
    public static readonly (string Id, string Name)[] All = [(Desktop, "桌面疊放"), (Calendar, "日曆"), (Clock, "時鐘"), (Weather, "天氣"), (Music, "音樂")];

    public static string? Name(string id) => All.FirstOrDefault(w => w.Id == id).Name;

    /// <summary>內容的代表值，改變時就該重畫；不是小工具則為 null。</summary>
    public static string? Key(string id) => id switch
    {
        Calendar => DateTime.Now.ToString("d"),
        Clock => DateTime.Now.ToString("t"),
        Weather => MiniDock.Weather.Label,
        Music => $"{Player.Title}|{Player.Playing}|{Player.Cover != null}",
        _ => null,
    };

    /// <summary>滑鼠移上去時顯示的文字。</summary>
    public static string? Label(string id) => id switch
    {
        Calendar => DateTime.Now.ToString("M月d日 dddd", CultureInfo.GetCultureInfo("zh-TW")),
        Clock => DateTime.Now.ToString("HH:mm"),
        Weather => MiniDock.Weather.Label,
        Music => Player.Title == "" ? "沒有正在播放的音樂" : Player.Title,
        _ => null,
    };

    public static BitmapSource Draw(string id)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            switch (id)
            {
                case Desktop: DrawDesktop(dc); break;
                case Calendar: DrawCalendar(dc); break;
                case Clock: DrawClock(dc); break;
                case Weather: DrawWeather(dc); break;
                default: DrawMusic(dc); break;
            }
        return Look.Render(visual, 256, 256);
    }

    static readonly Rect Full = new(0, 0, 256, 256);

    public static Brush Fade(uint top, uint bottom) => new LinearGradientBrush(Rgb(top), Rgb(bottom), 90);
    public static Color Rgb(uint c) => Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c);
    public static Pen Round(Brush brush, double width) => new(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

    static void Centered(DrawingContext dc, string text, double size, Brush brush, double y, FontWeight weight)
    {
        var t = Look.Text(text, size, brush, 1);
        t.SetFontWeight(weight);
        dc.DrawText(t, new Point(128 - t.Width / 2, y - t.Height / 2));
    }

    static void DrawDesktop(DrawingContext dc)
    {
        dc.DrawRectangle(Fade(0x5AC8FA, 0x2D6BE0), null, Full);
        for (int i = 0; i < 3; i++) // 疊起來的三張紙
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)(110 + i * 72), 255, 255, 255)), null, new Rect(74 - i * 14, 50 + i * 26, 108 + i * 28, 104), 16, 16);
        for (int i = 0; i < 3; i++)
            dc.DrawLine(Round(new SolidColorBrush(Rgb(0x8FB4EE)), 9), new(72, 130 + i * 24), new(i == 2 ? 130 : 184, 130 + i * 24));
    }

    static void DrawCalendar(DrawingContext dc)
    {
        dc.DrawRectangle(Fade(0xFFFFFF, 0xF0F0F4), null, Full);
        Centered(dc, DateTime.Now.ToString("ddd", CultureInfo.GetCultureInfo("zh-TW")), 46, new SolidColorBrush(Rgb(0xFF3B30)), 58, FontWeights.SemiBold);
        Centered(dc, DateTime.Now.Day.ToString(), 138, new SolidColorBrush(Rgb(0x1C1C1E)), 156, FontWeights.Light);
    }

    static void DrawClock(DrawingContext dc)
    {
        dc.DrawRectangle(Fade(0x3A3A3E, 0x161618), null, Full);
        dc.DrawEllipse(Brushes.White, null, new(128, 128), 106, 106);
        Point At(double turn, double r) => new(128 + r * Math.Sin(turn * 2 * Math.PI), 128 - r * Math.Cos(turn * 2 * Math.PI));
        for (int i = 0; i < 12; i++) dc.DrawLine(Round(Brushes.Black, i % 3 == 0 ? 8 : 4), At(i / 12.0, 92), At(i / 12.0, i % 3 == 0 ? 78 : 84));
        var now = DateTime.Now;
        dc.DrawLine(Round(Brushes.Black, 13), new(128, 128), At((now.Hour % 12 + now.Minute / 60.0) / 12, 52));
        dc.DrawLine(Round(Brushes.Black, 9), new(128, 128), At(now.Minute / 60.0, 78));
        dc.DrawEllipse(new SolidColorBrush(Rgb(0xFF9500)), null, new(128, 128), 9, 9);
    }

    static void DrawWeather(DrawingContext dc)
    {
        var (code, day) = (MiniDock.Weather.Code, MiniDock.Weather.Day);
        dc.DrawRectangle(Sky(code, day), null, Full);
        DrawSky(dc, code, day);
        Centered(dc, MiniDock.Weather.Temperature is { } t ? $"{t:0}°" : "–", 84, Brushes.White, 196, FontWeights.SemiBold);
    }

    public static Brush Sky(int code, bool day) => !day ? Fade(0x0B1B3A, 0x33507E) : code <= 1 ? Fade(0x2F8DF5, 0x86C8FF) : Fade(0x5B7C9E, 0xA3B9CC);

    /// <summary>太陽、月亮、雲、雨、雪；約佔 (58,22) 到 (200,146)。</summary>
    public static void DrawSky(DrawingContext dc, int code, bool day)
    {
        bool clear = code <= 1, rain = code is >= 51 and <= 67 or >= 80 and <= 82 or >= 95, snow = code is >= 71 and <= 77 or 85 or 86;
        if (code <= 2) dc.DrawEllipse(day ? Fade(0xFFE34D, 0xFFB800) : Fade(0xFFFFFF, 0xD5DDEE), null, clear ? new(128, 78) : new(160, 62), 40, 40);
        if (!clear)
        {
            var cloud = new GeometryGroup { FillRule = FillRule.Nonzero, Children = { new EllipseGeometry(new(98, 92), 28, 28), new EllipseGeometry(new(138, 76), 38, 38), new RectangleGeometry(new(72, 84, 112, 36), 18, 18) } };
            dc.DrawGeometry(Fade(0xFFFFFF, 0xDFE7F0), null, cloud);
            if (rain || snow)
                for (int i = 0; i < 3; i++)
                    dc.DrawLine(Round(new SolidColorBrush(Rgb(snow ? 0xFFFFFFu : 0x7FD0FF)), 8), new(100 + i * 30, 130), snow ? new(100 + i * 30, 130.1) : new(94 + i * 30, 144));
        }
    }

    static void DrawMusic(DrawingContext dc)
    {
        if (Look.Square(Player.Cover) is { } cover) dc.DrawImage(cover, Full);
        else
        {
            dc.DrawRectangle(Fade(0xFB5C74, 0xFA233B), null, Full);
            dc.DrawGeometry(null, Round(Brushes.White, 16), Geometry.Parse("M100,176 V84 L176,68 V160"));
            dc.DrawEllipse(Brushes.White, null, new(82, 178), 24, 19);
            dc.DrawEllipse(Brushes.White, null, new(158, 162), 24, 19);
        }
        if (Player.Title == "" || Player.Playing) return;
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), null, new(128, 128), 56, 56); // 暫停中
        dc.DrawGeometry(Brushes.White, null, Geometry.Parse("M108,96 L162,128 L108,160 Z"));
    }

    /// <summary>設定天氣地點的兩個選項。</summary>
    public static void AddCity(ItemCollection items, Settings settings)
    {
        items.Add("使用目前位置", async () =>
        {
            settings.City = MiniDock.Weather.Here;
            settings.Save();
            if (await MiniDock.Weather.Locate() == null) Shell.Launch("ms-settings:privacy-location"); // 讓使用者開啟定位
            MiniDock.Weather.Update(settings.City, true);
        }, settings.City == MiniDock.Weather.Here);
        items.Add("設定城市⋯", () => AskCity(settings));
    }

    public static void AskCity(Settings settings)
    {
        if (Ask("天氣：輸入城市（例如 Taipei）", settings.City == MiniDock.Weather.Here ? "" : settings.City) is not { Length: > 0 } city) return;
        settings.City = city;
        settings.Save();
        MiniDock.Weather.Update(city);
    }

    /// <summary>簡單的文字輸入視窗；取消則為 null。</summary>
    public static string? Ask(string title, string value)
    {
        var box = new TextBox { Text = value, FontSize = 15, Padding = new(6), Margin = new(0, 0, 0, 12) };
        var ok = new Button { Content = "確定", IsDefault = true, Padding = new(20, 6, 20, 6), HorizontalAlignment = HorizontalAlignment.Right };
        var window = new Window
        {
            Title = title, Width = 340, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, FontFamily = Look.Font,
            Content = new StackPanel { Margin = new(16), Children = { box, ok } },
        };
        ok.Click += (_, _) => window.DialogResult = true;
        window.Loaded += (_, _) => { window.Activate(); box.Focus(); box.SelectAll(); };
        return window.ShowDialog() == true ? box.Text.Trim() : null;
    }
}

/// <summary>Open‑Meteo 天氣（免費、免金鑰）。只送出使用者自己輸入的城市。</summary>
static class Weather
{
    public static double? Temperature;
    public static int Code;
    public static bool Day = true;
    public const string Here = "目前位置";
    public static string Label = "點一下設定城市";

    public static string Place = "";
    public static double High, Low;
    public static DateTime Sunrise, Sunset;
    public static List<(DateTime Time, double Temperature, int Code, bool Day)> Hours = [];
    public static DateTime Updated;          // 資料有更新時改變，小工具據此重畫
    static TimeSpan offset;
    public static DateTime Now => DateTime.UtcNow + offset; // 該城市的當地時間

    static string city = "";
    static DateTime next;

    /// <summary>每 30 分鐘更新一次；失敗則 2 分鐘後重試。</summary>
    public static async void Update(string wanted, bool now = false)
    {
        if (wanted == "" || !now && wanted == city && DateTime.UtcNow < next) return;
        (city, next) = (wanted, DateTime.UtcNow.AddMinutes(2));
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            string latitude, longitude;
            if (wanted == Here)
            {
                if (await Locate() is not { } here) { if (Temperature == null || Place != Here) (Temperature, Place, Label) = (null, "", "Windows 未允許定位"); return; }
                (latitude, longitude) = here;
            }
            else
            {
                using var places = JsonDocument.Parse(await http.GetStringAsync($"https://geocoding-api.open-meteo.com/v1/search?count=1&language=zh&name={Uri.EscapeDataString(wanted)}"));
                if (!places.RootElement.TryGetProperty("results", out var results)) { (Temperature, Label) = (null, $"找不到「{wanted}」"); return; }
                string At(string axis) => results[0].GetProperty(axis).GetDouble().ToString(CultureInfo.InvariantCulture);
                (latitude, longitude) = (At("latitude"), At("longitude"));
            }
            using var data = JsonDocument.Parse(await http.GetStringAsync($"https://api.open-meteo.com/v1/forecast?latitude={latitude}&longitude={longitude}&timezone=auto&forecast_days=2&current=temperature_2m,weather_code,is_day&hourly=temperature_2m,weather_code,is_day&daily=temperature_2m_max,temperature_2m_min,sunrise,sunset"));
            if (wanted != city) return; // 等待時又換了城市
            Read(wanted, data.RootElement);
            next = DateTime.UtcNow.AddMinutes(30);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            if (Temperature == null) Label = "無法取得天氣";
        }
    }

    /// <summary>Windows 定位；只取到小數兩位（約一公里），足夠查天氣。不允許或失敗時為 null。</summary>
    public static async Task<(string Latitude, string Longitude)?> Locate()
    {
        try
        {
            if (await Geolocator.RequestAccessAsync() != GeolocationAccessStatus.Allowed) return null;
            var at = (await new Geolocator { DesiredAccuracy = PositionAccuracy.Default }.GetGeopositionAsync(TimeSpan.FromHours(1), TimeSpan.FromSeconds(20))).Coordinate.Point.Position;
            return (at.Latitude.ToString("0.00", CultureInfo.InvariantCulture), at.Longitude.ToString("0.00", CultureInfo.InvariantCulture));
        }
        catch { return null; } // 定位服務關閉或逾時
    }

    static void Read(string place, JsonElement root)
    {
        var (now, day, hours) = (root.GetProperty("current"), root.GetProperty("daily"), root.GetProperty("hourly"));
        Temperature = now.GetProperty("temperature_2m").GetDouble();
        Code = now.GetProperty("weather_code").GetInt32();
        Day = now.GetProperty("is_day").GetInt32() == 1;
        offset = TimeSpan.FromSeconds(root.GetProperty("utc_offset_seconds").GetInt32());
        (High, Low) = (day.GetProperty("temperature_2m_max")[0].GetDouble(), day.GetProperty("temperature_2m_min")[0].GetDouble());
        static DateTime Time(JsonElement e) => DateTime.Parse(e.GetString()!, CultureInfo.InvariantCulture);
        (Sunrise, Sunset) = (Time(day.GetProperty("sunrise")[0]), Time(day.GetProperty("sunset")[0]));
        Hours = [.. hours.GetProperty("time").EnumerateArray().Select((t, i) => (Time(t), hours.GetProperty("temperature_2m")[i].GetDouble(), hours.GetProperty("weather_code")[i].GetInt32(), hours.GetProperty("is_day")[i].GetInt32() == 1))];
        (Place, Updated) = (place, DateTime.UtcNow);
        Label = $"{place} {Temperature:0}°C {Describe(Code)}";
    }

    public static string Describe(int code) => code switch
    {
        <= 1 => "晴", 2 => "多雲", 3 => "陰", 45 or 48 => "霧", <= 57 => "毛毛雨", <= 67 => "雨", <= 77 => "雪", <= 82 => "陣雨", <= 86 => "陣雪", _ => "雷雨",
    };
}

/// <summary>系統目前的媒體播放（Spotify、瀏覽器、媒體播放器等都適用）。</summary>
static class Player
{
    public static string Title = "";
    public static bool Playing;
    public static BitmapSource? Cover;

    static GlobalSystemMediaTransportControlsSessionManager? manager;
    static bool busy;

    public static async void Update()
    {
        if (busy) return;
        busy = true;
        try
        {
            manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (manager.GetCurrentSession() is not { } session) { (Title, Playing, Cover) = ("", false, null); return; }
            Playing = session.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var media = await session.TryGetMediaPropertiesAsync();
            var title = media.Artist is { Length: > 0 } artist ? $"{media.Title} — {artist}" : media.Title;
            if (title != Title) (Title, Cover) = (title, null);
            if (Cover != null || media.Thumbnail == null) return;
            using var stream = (await media.Thumbnail.OpenReadAsync()).AsStreamForRead();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            memory.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 480;
            image.StreamSource = memory;
            image.EndInit();
            image.Freeze();
            Cover = image;
        }
        catch { } // 播放器剛好關閉，或系統不支援：下次再試
        finally { busy = false; }
    }

    /// <summary>0 = 播放／暫停，1 = 下一首，-1 = 上一首。</summary>
    public static async void Command(int step)
    {
        try
        {
            if (manager?.GetCurrentSession() is not { } session) return;
            await (step == 0 ? session.TryTogglePlayPauseAsync() : step > 0 ? session.TrySkipNextAsync() : session.TrySkipPreviousAsync());
            Update();
        }
        catch { }
    }
}
