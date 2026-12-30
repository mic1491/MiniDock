using System.Runtime.InteropServices;
using System.Text;

namespace MiniDock;

record WifiNetwork(string Name, string Profile, int Signal, bool Secured, bool Connected);

/// <summary>Wi‑Fi 清單與連線（wlanapi）、已配對的藍牙裝置（bluetoothapis）。</summary>
static class Wireless
{
    static Guid adapter;

    /// <summary>附近的網路，已連線的在最前面，其餘依訊號排序。Denied：Windows 11 需要開啟位置權限才能讀取。</summary>
    public static (List<WifiNetwork> Networks, bool Denied) Networks(bool scan) => WithWlan<(List<WifiNetwork>, bool)>(handle =>
    {
        if (scan) WlanScan(handle, ref adapter, 0, 0, 0);
        int error = WlanGetAvailableNetworkList(handle, ref adapter, 0, 0, out nint data);
        if (error != 0) return ([], error == 5);
        var list = new List<WifiNetwork>();
        for (int i = 0; i < Marshal.ReadInt32(data); i++)
        {
            nint n = data + 8 + i * 628; // WLAN_AVAILABLE_NETWORK
            var ssid = new byte[Math.Min(32, Marshal.ReadInt32(n + 512))];
            Marshal.Copy(n + 516, ssid, 0, ssid.Length);
            if (ssid.Length > 0) list.Add(new(Encoding.UTF8.GetString(ssid), Marshal.PtrToStringUni(n)!, Marshal.ReadInt32(n + 604), Marshal.ReadInt32(n + 608) != 0, (Marshal.ReadInt32(n + 620) & 1) != 0));
        }
        WlanFreeMemory(data);
        return ([.. list.OrderByDescending(n => n.Connected).ThenByDescending(n => n.Profile != "").ThenByDescending(n => n.Signal).DistinctBy(n => n.Name)], false);
    }, ([], false));

    /// <summary>用 Windows 已儲存的設定連線；密碼由 Windows 保管。</summary>
    public static void Connect(string profile) => WithWlan(handle =>
    {
        var p = new Connection { Profile = profile, BssType = 1 };
        return WlanConnect(handle, ref adapter, ref p, 0);
    }, 0);

    static T WithWlan<T>(Func<nint, T> action, T none)
    {
        try
        {
            if (WlanOpenHandle(2, 0, out _, out nint handle) != 0) return none;
            try
            {
                if (WlanEnumInterfaces(handle, 0, out nint adapters) != 0) return none;
                bool any = Marshal.ReadInt32(adapters) > 0;
                if (any) adapter = Marshal.PtrToStructure<Guid>(adapters + 8);
                WlanFreeMemory(adapters);
                return any ? action(handle) : none;
            }
            finally { WlanCloseHandle(handle, 0); }
        }
        catch (DllNotFoundException) { return none; } // 沒有安裝無線網路功能
    }

    public static bool BluetoothOn()
    {
        int size = 4;
        nint find = BluetoothFindFirstRadio(ref size, out nint radio);
        if (find == 0) return false;
        CloseHandle(radio);
        BluetoothFindRadioClose(find);
        return true;
    }

    public static List<(string Name, bool Connected)> BluetoothDevices()
    {
        var list = new List<(string, bool)>();
        var search = new Search { Size = Marshal.SizeOf<Search>(), Authenticated = 1, Remembered = 1, Connected = 1 };
        var device = new Device { Size = Marshal.SizeOf<Device>() };
        nint find = BluetoothFindFirstDevice(ref search, ref device);
        if (find == 0) return list;
        do list.Add((device.Name, device.Connected != 0)); while (BluetoothFindNextDevice(find, ref device));
        BluetoothFindDeviceClose(find);
        return [.. list.OrderByDescending(d => d.Item2)];
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Connection { public int Mode; [MarshalAs(UnmanagedType.LPWStr)] public string Profile; public nint Ssid, Bssids; public int BssType, Flags; }
    [StructLayout(LayoutKind.Sequential)]
    struct Search { public int Size, Authenticated, Remembered, Unknown, Connected, Inquiry; public byte Timeout; public nint Radio; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Device
    {
        public int Size; public long Address; public int Class, Connected, Remembered, Authenticated;
        public long Seen1, Seen2, Used1, Used2;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string Name;
    }

    [DllImport("wlanapi")] static extern int WlanOpenHandle(int version, nint reserved, out int negotiated, out nint handle);
    [DllImport("wlanapi")] static extern int WlanCloseHandle(nint handle, nint reserved);
    [DllImport("wlanapi")] static extern int WlanEnumInterfaces(nint handle, nint reserved, out nint list);
    [DllImport("wlanapi")] static extern int WlanScan(nint handle, ref Guid adapter, nint ssid, nint data, nint reserved);
    [DllImport("wlanapi")] static extern int WlanGetAvailableNetworkList(nint handle, ref Guid adapter, int flags, nint reserved, out nint list);
    [DllImport("wlanapi")] static extern int WlanConnect(nint handle, ref Guid adapter, ref Connection parameters, nint reserved);
    [DllImport("wlanapi")] static extern void WlanFreeMemory(nint memory);
    [DllImport("bluetoothapis")] static extern nint BluetoothFindFirstRadio(ref int size, out nint radio);
    [DllImport("bluetoothapis")] static extern bool BluetoothFindRadioClose(nint find);
    [DllImport("bluetoothapis")] static extern nint BluetoothFindFirstDevice(ref Search search, ref Device device);
    [DllImport("bluetoothapis")] static extern bool BluetoothFindNextDevice(nint find, ref Device device);
    [DllImport("bluetoothapis")] static extern bool BluetoothFindDeviceClose(nint find);
    [DllImport("kernel32")] static extern bool CloseHandle(nint h);
}
