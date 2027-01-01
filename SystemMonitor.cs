using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;

namespace MiniDock;

record DiskInfo(string Name, int Health, int? Temperature, int? Life);
record Details(double? Gpu, double? GpuTemperature, double Down, double Up, List<(string Name, long Free, long Total)> Drives, List<DiskInfo> Disks, List<(string Name, double Cpu, long Memory)> Top);

/// <summary>系統狀態。CPU 與記憶體隨時更新；其他項目只有面板打開時才讀取。讀不到的項目為 null，不需要管理員權限或驅動程式。</summary>
static class SystemMonitor
{
    public static int Cpu { get; private set; }
    public static int Memory { get; private set; }
    public static long MemoryUsed { get; private set; }
    public static long MemoryTotal { get; private set; }
    /// <summary>有硬碟回報警告或故障。</summary>
    public static bool DiskTrouble { get; private set; }

    static long idle, busy;

    public static void Update()
    {
        if (GetSystemTimes(out long i, out long kernel, out long user) && kernel + user > busy)
        {
            Cpu = (int)Math.Clamp(100 - 100.0 * (i - idle) / (kernel + user - busy), 0, 100); // kernel 已包含 idle
            (idle, busy) = (i, kernel + user);
        }
        var m = new MemoryStatus { Size = Marshal.SizeOf<MemoryStatus>() };
        if (GlobalMemoryStatusEx(ref m)) (Memory, MemoryTotal, MemoryUsed) = (m.Load, m.Total, m.Total - m.Available);
    }

    // ───── 面板的詳細資料（在背景執行緒呼叫）─────

    static Dictionary<int, TimeSpan> processes = [];
    static long received, sent, lastTime;
    static nint query, counter;
    static List<DiskInfo>? disks;

    static readonly Lock gate = new();

    public static Details Read()
    {
        using var _ = gate.EnterScope();
        long now = Stopwatch.GetTimestamp();
        double seconds = lastTime == 0 ? 0 : Stopwatch.GetElapsedTime(lastTime, now).TotalSeconds;
        lastTime = now;
        var (down, up) = Network(seconds);
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => (d.Name.TrimEnd('\\'), d.AvailableFreeSpace, d.TotalSize)).ToList();
        return new(GpuLoad(), GpuTemperature(), down, up, drives, disks ??= Disks(), Processes(seconds));
    }

    /// <summary>面板關閉：釋放計數器，下次打開重新開始。</summary>
    public static void Stop()
    {
        using var _ = gate.EnterScope();
        if (query != 0) PdhCloseQuery(query);
        (query, lastTime, processes, disks) = (0, 0, [], null);
    }

    static (double, double) Network(double seconds)
    {
        long r = 0, s = 0;
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0))
            {
                var data = n.GetIPStatistics();
                (r, s) = (r + data.BytesReceived, s + data.BytesSent);
            }
        }
        catch (NetworkInformationException) { }
        var speed = seconds > 0 ? (Math.Max(0, r - received) / seconds, Math.Max(0, s - sent) / seconds) : (0, 0);
        (received, sent) = (r, s);
        return speed;
    }

    /// <summary>最耗資源的 5 個程式，同名的合併計算。</summary>
    static List<(string, double, long)> Processes(double seconds)
    {
        var times = new Dictionary<int, TimeSpan>();
        var all = new List<(string Name, double Cpu, long Memory)>();
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                if (p.Id == 0) continue;
                double cpu = 0;
                try
                {
                    times[p.Id] = p.TotalProcessorTime;
                    if (seconds > 0 && processes.TryGetValue(p.Id, out var before)) cpu = Math.Max(0, (times[p.Id] - before).TotalSeconds) / seconds / Environment.ProcessorCount * 100;
                }
                catch { } // 系統保護的程式，或剛好結束
                try { all.Add((p.ProcessName, cpu, p.WorkingSet64)); } catch { }
            }
        processes = times;
        return [.. all.GroupBy(p => p.Name).Select(g => (g.Key, g.Sum(p => p.Cpu), g.Sum(p => p.Memory)))
            .OrderByDescending(p => p.Item2 + 100.0 * p.Item3 / Math.Max(1, MemoryTotal)).Take(5)];
    }

    // ───── 顯示卡 ─────

    /// <summary>與工作管理員相同的計數器：各引擎中最忙的那一個。</summary>
    static double? GpuLoad()
    {
        if (query == 0)
        {
            if (PdhOpenQuery(0, 0, out query) != 0) return null;
            if (PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", 0, out counter) != 0) counter = 0;
            if (counter != 0) PdhCollectQueryData(query);
            return null; // 要兩次取樣才有數字
        }
        if (counter == 0 || PdhCollectQueryData(query) != 0) return null;
        int size = 0;
        PdhGetFormattedCounterArray(counter, 0x200, ref size, out _, 0);
        if (size == 0) return null;
        nint data = Marshal.AllocHGlobal(size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, 0x200, ref size, out int count, data) != 0) return null;
            var engines = new Dictionary<string, double>();
            for (int i = 0; i < count; i++)
            {
                nint item = data + i * 24; // 名稱、狀態、數值
                var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item))!;
                name = name[Math.Max(0, name.IndexOf("luid", StringComparison.Ordinal))..]; // 去掉 pid：同一引擎的各程式相加
                if (Marshal.ReadInt32(item + 8) is 0 or 1) engines[name] = engines.GetValueOrDefault(name) + BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item + 16));
            }
            return engines.Count == 0 ? null : Math.Min(100, engines.Values.Max());
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    /// <summary>由顯示卡驅動回報；有多張時取最高的。</summary>
    static double? GpuTemperature()
    {
        double? highest = null;
        nint list = Marshal.AllocHGlobal(20 * 16), data = Marshal.AllocHGlobal(64);
        try
        {
            var adapters = new Adapters { Count = 16, List = list };
            if (D3DKMTEnumAdapters2(ref adapters) != 0) return null;
            for (int i = 0; i < adapters.Count; i++)
            {
                int handle = Marshal.ReadInt32(list + i * 20);
                for (int b = 0; b < 64; b += 8) Marshal.WriteInt64(data + b, 0);
                var ask = new AdapterQuery { Adapter = handle, Type = 62, Data = data, Size = 64 }; // KMTQAITYPE_ADAPTERPERFDATA
                if (D3DKMTQueryAdapterInfo(ref ask) == 0 && Marshal.ReadInt32(data + 56) is > 0 and < 1500 and var tenths) highest = Math.Max(highest ?? 0, tenths / 10.0);
                D3DKMTCloseAdapter(ref handle);
            }
        }
        catch (EntryPointNotFoundException) { }
        finally { Marshal.FreeHGlobal(list); Marshal.FreeHGlobal(data); }
        return highest;
    }

    // ───── 硬碟 ─────

    public static void CheckDisks() => DiskTrouble = Disks().Any(d => d.Health is 1 or 2);

    /// <summary>Health：0 良好、1 警告、2 故障、其他未知。</summary>
    static List<DiskInfo> Disks()
    {
        var found = new List<DiskInfo>();
        foreach (var disk in Wmi.Query(@"root\microsoft\windows\storage", "SELECT * FROM MSFT_PhysicalDisk"))
            try
            {
                var (temperature, life) = Device(Convert.ToString(Wmi.Get(disk, "DeviceId"))!);
                found.Add(new(Convert.ToString(Wmi.Get(disk, "FriendlyName"))!.Trim(), Convert.ToInt32(Wmi.Get(disk, "HealthStatus")), temperature, life));
            }
            catch { }
        DiskTrouble = found.Any(d => d.Health is 1 or 2);
        return found;
    }

    /// <summary>直接詢問硬碟：溫度，以及 NVMe 的剩餘壽命。不讀取任何檔案內容。</summary>
    static (int? Temperature, int? Life) Device(string number)
    {
        nint device = CreateFile(@"\\.\PhysicalDrive" + number, 0, 3, 0, 3, 0, 0);
        if (device == -1) return default;
        try
        {
            int? temperature = null, life = null;
            var data = new byte[560];
            if (DeviceIoControl(device, 0x2D1400, [52, 0, 0], 12, data, data.Length, out int got, 0) && got >= 28 && BitConverter.ToInt16(data, 12) > 0) // StorageDeviceTemperatureProperty
                temperature = BitConverter.ToInt16(data, 26);
            data = new byte[560];
            int[] health = [50, 0, 3, 2, 2, 0, 40, 512, 0, 0, 0, 0]; // NVMe 的 SMART／Health 紀錄
            Buffer.BlockCopy(health, 0, data, 0, 48);
            if (DeviceIoControl(device, 0x2D1400, data, data.Length, data, data.Length, out got, 0) && got >= 560 && BitConverter.ToUInt16(data, 49) is > 200 and < 450 and var kelvin)
                (temperature, life) = (kelvin - 273, Math.Max(0, 100 - data[53]));
            return (temperature is > 0 and < 120 ? temperature : null, life);
        }
        finally { CloseHandle(device); }
    }

    struct MemoryStatus { public int Size, Load; public long Total, Available, A, B, C, D, E; }
    struct Adapters { public int Count; public nint List; }
    struct AdapterQuery { public int Adapter, Type; public nint Data; public int Size; }

    [DllImport("kernel32")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern nint CreateFile(string name, int access, int share, nint security, int mode, int flags, nint template);
    [DllImport("kernel32")] static extern bool DeviceIoControl(nint device, int code, int[] input, int inputSize, byte[] output, int outputSize, out int got, nint overlapped);
    [DllImport("kernel32")] static extern bool DeviceIoControl(nint device, int code, byte[] input, int inputSize, byte[] output, int outputSize, out int got, nint overlapped);
    [DllImport("kernel32")] static extern bool CloseHandle(nint handle);
    [DllImport("gdi32")] static extern int D3DKMTEnumAdapters2(ref Adapters adapters);
    [DllImport("gdi32")] static extern int D3DKMTQueryAdapterInfo(ref AdapterQuery query);
    [DllImport("gdi32")] static extern int D3DKMTCloseAdapter(ref int adapter);
    [DllImport("pdh")] static extern int PdhOpenQuery(nint source, nint user, out nint query);
    [DllImport("pdh", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(nint query, string path, nint user, out nint counter);
    [DllImport("pdh")] static extern int PdhCollectQueryData(nint query);
    [DllImport("pdh", EntryPoint = "PdhGetFormattedCounterArrayW")] static extern int PdhGetFormattedCounterArray(nint counter, int format, ref int size, out int count, nint items);
    [DllImport("pdh")] static extern int PdhCloseQuery(nint query);
}

/// <summary>用 COM 查詢 WMI，不需要另外的套件。不支援時沒有結果。</summary>
static class Wmi
{
    public static object? Call(object target, string name, BindingFlags kind, params object[] args) => target.GetType().InvokeMember(name, kind, null, target, args);
    public static object? Get(object target, string name) => Call(target, name, BindingFlags.GetProperty);

    public static List<object> Query(string space, string query)
    {
        try { return [.. ((IEnumerable)Call(Marshal.BindToMoniker("winmgmts:" + space), "ExecQuery", BindingFlags.InvokeMethod, query)!).Cast<object>()]; }
        catch { return []; }
    }
}

/// <summary>網路測速，使用 Cloudflare 的公開測速伺服器。只有按下按鈕才會執行，約 11 秒。</summary>
static class SpeedTest
{
    const string Server = "https://speed.cloudflare.com/";
    public static string Status { get; private set; } = "";
    public static bool Running { get; private set; }

    public static async Task Run()
    {
        if (Running) return;
        Running = true;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            Status = "測試延遲⋯";
            double ping = double.MaxValue;
            for (int i = 0; i < 5; i++) // 第一次包含建立連線，取最短的
            {
                long start = Stopwatch.GetTimestamp();
                await http.GetByteArrayAsync(Server + "__down?bytes=0");
                ping = Math.Min(ping, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            Status = "測試下載⋯";
            double down = await Measure(async (add, stop) =>
            {
                using var response = await http.GetAsync(Server + "__down?bytes=25000000", HttpCompletionOption.ResponseHeadersRead, stop);
                response.EnsureSuccessStatusCode();
                using var stream = await response.Content.ReadAsStreamAsync(stop);
                var buffer = new byte[65536];
                for (int n; (n = await stream.ReadAsync(buffer, stop)) > 0;) add(n);
            });
            Status = $"下載 {down:0} Mbps　測試上傳⋯";
            var block = new byte[500_000];
            double up = await Measure(async (add, stop) =>
            {
                using var response = await http.PostAsync(Server + "__up", new ByteArrayContent(block), stop);
                response.EnsureSuccessStatusCode();
                add(block.Length);
            });
            Status = $"下載 {down:0.#}　上傳 {up:0.#} Mbps　延遲 {ping:0} ms";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { Status = "測速失敗，請稍後再試"; }
        finally { Running = false; }
    }

    /// <summary>6 條連線同時跑 5 秒；第 1 秒還在加速，不列入計算。被伺服器限流的連線會提早停止，只計算到最後收到資料為止。</summary>
    static async Task<double> Measure(Func<Action<int>, CancellationToken, Task> transfer)
    {
        long bytes = 0, start = Stopwatch.GetTimestamp(), last = start;
        using var stop = new CancellationTokenSource(5000);
        async Task Loop()
        {
            try { while (true) await transfer(n => { Interlocked.Add(ref bytes, n); Interlocked.Exchange(ref last, Stopwatch.GetTimestamp()); }, stop.Token); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.TooManyRequests && Interlocked.Read(ref bytes) > 0) { }
        }
        var all = Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(Loop)));
        long before = 0;
        if (await Task.WhenAny(all, Task.Delay(1000)) != all) (before, start) = (Interlocked.Read(ref bytes), Stopwatch.GetTimestamp());
        await all;
        return (bytes - before) * 8 / 1e6 / Math.Max(0.1, Stopwatch.GetElapsedTime(start, last).TotalSeconds);
    }
}
