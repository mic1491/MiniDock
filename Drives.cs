using System.IO;
using System.Runtime.InteropServices;

namespace MiniDock;

/// <summary>外接裝置：USB 隨身碟、外接硬碟、SD 卡。插入時顯示在桌面，可以安全退出。</summary>
static class Drives
{
    public const string Group = "外接裝置";
    const int Usb = 7, Firewire = 4, Sd = 12, Mmc = 13;

    static List<(string Id, string Name)> list = [];
    static volatile int checks = 1;
    static int letters;

    /// <summary>Windows 通知裝置有變動。磁碟機要過一下才讀得到，所以多檢查幾次。</summary>
    public static void Changed() => checks = 4;

    /// <summary>只有裝置變動時才真正讀取，平常不會吵醒休眠中的硬碟。在背景執行緒呼叫。</summary>
    public static List<(string Id, string Name)> List()
    {
        int now = GetLogicalDrives();
        if (now != letters) (letters, checks) = (now, 4);
        if (checks <= 0) return list;
        checks--;
        var found = new List<(string, string)>();
        foreach (var drive in DriveInfo.GetDrives())
            try
            {
                if (drive.DriveType is not (DriveType.Removable or DriveType.Fixed)) continue;
                int bus = Bus(drive.Name);
                if (drive.DriveType == DriveType.Fixed && bus is not (Usb or Firewire or Sd or Mmc) || !drive.IsReady) continue; // 沒插卡的讀卡機不顯示
                var label = drive.VolumeLabel.Trim();
                if (label == "") label = bus is Sd or Mmc ? "SD 卡" : drive.DriveType == DriveType.Fixed ? "外接硬碟" : "USB 磁碟";
                found.Add((drive.Name, $"{label} ({drive.Name[..2]})"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // 剛好被拔掉，或已加密鎖定
        return list = found;
    }

    /// <summary>安全退出；成功為 null，否則為原因。寫入中或有檔案開啟時 Windows 會拒絕，不會強制移除。</summary>
    public static string? Eject(string root)
    {
        try
        {
            int number = Number(@"\\.\" + root[..2]), bus = Bus(root);
            if (number < 0) return "找不到這個裝置，可能已經移除。";
            bool shared = DriveInfo.GetDrives().Count(d => d.DriveType is DriveType.Removable or DriveType.Fixed && Number(@"\\.\" + d.Name[..2]) == number) > 1;
            // 隨身碟與讀卡機：先只退出媒體，讀卡機才能繼續使用
            if (!shared && new DriveInfo(root).DriveType == DriveType.Removable)
            {
                if (!EjectMedia(root)) return Busy;
                Thread.Sleep(600);
                if (!new DriveInfo(root).IsReady) return null;
            }
            return Remove(number, bus is Sd or Mmc);
        }
        finally { Changed(); }
    }

    const string Busy = "還有程式或檔案正在使用它。請關閉後再試一次，先不要拔除。";
    const string Unsupported = "Windows 沒辦法退出這個裝置。請關機後再拔除，或用工作列的「安全地移除硬體」。";

    static bool EjectMedia(string root)
    {
        nint volume = CreateFile(@"\\.\" + root[..2], unchecked((int)0xC0000000), 3, 0, 3, 0, 0);
        if (volume == -1) return false;
        try
        {
            bool locked = false;
            for (int i = 0; i < 10 && !(locked = Control(volume, 0x90018)); i++) Thread.Sleep(200); // FSCTL_LOCK_VOLUME：有檔案開啟時會失敗
            if (!locked || !Control(volume, 0x90020)) return false; // FSCTL_DISMOUNT_VOLUME：寫入剩餘資料並卸載
            Control(volume, 0x2D4808); // IOCTL_STORAGE_EJECT_MEDIA；不支援的隨身碟由 Remove 處理
            return true;
        }
        finally { CloseHandle(volume); }
    }

    /// <summary>與「安全地移除硬體」相同：由磁碟編號找到裝置，請 Windows 移除。</summary>
    static string? Remove(int number, bool card)
    {
        var disks = new Guid("53F56307-B6BF-11D0-94F2-00A0C91EFB8B");
        if (CM_Get_Device_Interface_List_Size(out int length, disks, null, 0) != 0) return Unsupported;
        var names = new char[length];
        if (CM_Get_Device_Interface_List(disks, null, names, length, 0) != 0) return Unsupported;
        foreach (var name in new string(names).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Number(name) != number) continue;
            var id = new byte[800];
            int size = id.Length;
            var instance = new PropertyKey { Format = new("78C34FC8-104A-4ACA-9EA4-524D52996E57"), Id = 256 }; // DEVPKEY_Device_InstanceId
            if (CM_Get_Device_Interface_Property(name, instance, out _, id, ref size, 0) != 0) return Unsupported;
            if (CM_Locate_DevNode(out int device, System.Text.Encoding.Unicode.GetString(id, 0, size).TrimEnd('\0'), 0) != 0) return Unsupported;
            if (!card && CM_Get_Parent(out int parent, device, 0) == 0) device = parent; // 磁碟的上一層才是整個 USB 裝置
            int veto = 0;
            for (int i = 0; i < 3; i++)
            {
                if (CM_Request_Device_Eject(device, out veto, new char[260], 260, 0) == 0 && veto == 0) return null;
                Thread.Sleep(400);
            }
            return veto == 8 ? Unsupported : Busy; // 8：裝置本身不能退出
        }
        return Unsupported;
    }

    /// <summary>磁碟的連接方式；讀不到為 0。不讀取內容。</summary>
    static int Bus(string root)
    {
        var data = new byte[1024];
        return Query(@"\\.\" + root[..2], 0x2D1400, new byte[12], data) >= 32 ? BitConverter.ToInt32(data, 28) : 0;
    }

    /// <summary>磁碟編號；不是磁碟為 -1。</summary>
    static int Number(string path)
    {
        var data = new byte[12];
        return Query(path, 0x2D1080, [], data) >= 12 && BitConverter.ToInt32(data, 0) == 7 ? BitConverter.ToInt32(data, 4) : -1;
    }

    static int Query(string path, int code, byte[] input, byte[] output)
    {
        nint device = CreateFile(path, 0, 3, 0, 3, 0, 0);
        if (device == -1) return 0;
        try { return DeviceIoControl(device, code, input, input.Length, output, output.Length, out int got, 0) ? got : 0; }
        finally { CloseHandle(device); }
    }

    static bool Control(nint device, int code) => DeviceIoControl(device, code, [], 0, [], 0, out _, 0);

    struct PropertyKey { public Guid Format; public int Id; }

    [DllImport("kernel32")] static extern int GetLogicalDrives();
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern nint CreateFile(string name, int access, int share, nint security, int mode, int flags, nint template);
    [DllImport("kernel32")] static extern bool DeviceIoControl(nint device, int code, byte[] input, int inputSize, byte[] output, int outputSize, out int got, nint overlapped);
    [DllImport("kernel32")] static extern bool CloseHandle(nint handle);
    [DllImport("cfgmgr32", EntryPoint = "CM_Get_Device_Interface_List_SizeW", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_List_Size(out int length, in Guid kind, string? device, int flags);
    [DllImport("cfgmgr32", EntryPoint = "CM_Get_Device_Interface_ListW", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_List(in Guid kind, string? device, [Out] char[] buffer, int length, int flags);
    [DllImport("cfgmgr32", EntryPoint = "CM_Get_Device_Interface_PropertyW", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_Property(string name, in PropertyKey key, out int type, byte[] buffer, ref int size, int flags);
    [DllImport("cfgmgr32", EntryPoint = "CM_Locate_DevNodeW", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNode(out int device, string id, int flags);
    [DllImport("cfgmgr32")] static extern int CM_Get_Parent(out int parent, int device, int flags);
    [DllImport("cfgmgr32", EntryPoint = "CM_Request_Device_EjectW", CharSet = CharSet.Unicode)] static extern int CM_Request_Device_Eject(int device, out int veto, [Out] char[] name, int length, int flags);
}
