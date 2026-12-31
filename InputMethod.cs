using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MiniDock;

/// <summary>一個已啟用的輸入法或鍵盤配置。</summary>
record InputMethod(string Name, string Badge, InputMethod.Profile Data)
{
    static readonly object? Manager = Create();
    static Guid keyboards = new("34745C63-B2F0-4784-8B67-5E12C8701A31");

    static object? Create()
    {
        try { return Activator.CreateInstance(Type.GetTypeFromCLSID(new("33C53A50-F456-4884-B049-85FD643ECFED"))!); }
        catch { return null; }
    }

    public static List<InputMethod> Enabled()
    {
        var list = new List<InputMethod>();
        try
        {
            if (Manager is not IProfileManager manager || manager.EnumProfiles(0, out var profiles) != 0) return list;
            while (profiles.Next(1, out var p, out int count) == 0 && count == 1)
                if ((p.Flags & 2) != 0 && (p.Type == 2 || p.Category == keyboards)) list.Add(From(p));
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { }
        return list;
    }

    /// <summary>視窗目前的輸入法圖示文字，以及是否為中文（母語）模式；讀不到模式則為 null。</summary>
    public static (string Badge, bool? Native) Current(nint hwnd)
    {
        int language = Shell.KeyboardLanguage(hwnd);
        bool? native = (language & 0x3FF) is 0x04 or 0x11 or 0x12 ? Shell.ImeNative(hwnd) : null;
        if (native == false) return ("英", native);
        return (Active(language)?.Badge ?? Code(language), native);
    }

    // Windows 只告訴每個執行緒它自己的輸入法，沒有公開方法能問別的程式，而注音和速成的語言代碼又相同。
    // 所以同時看三個來源，哪一個有變動就跟著哪一個。
    static readonly Guid[] seen = new Guid[3];
    static Guid active, fresh;
    static int calls;
    static List<InputMethod> known = [];

    public bool IsActive => Data.Id == active;

    static InputMethod? Active(int language)
    {
        // 新的執行緒會從系統目前的輸入法開始；放到背景查，下一次再讀結果。比較耗資源，所以約每秒一次
        if (calls++ % 3 == 0) Probe(language);

        using var key = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\CTF\Assemblies\0x{language:x8}\{keyboards:B}");
        Guid.TryParse(key?.GetValue("Profile") as string, out var saved);

        Guid[] now = [Read(Manager, language), fresh, saved];
        bool changed = false;
        for (int n = 0; n < now.Length; n++)
        {
            if (now[n] == default || now[n] == seen[n]) continue;
            if (seen[n] != default || active == default) active = now[n];
            seen[n] = now[n];
            changed = true;
        }
        if (changed) known = Enabled();
#if IMELOG
        if (changed) File.AppendAllText(Path.Combine(Settings.Folder, "ime.log"),
            $"{DateTime.Now:HH:mm:ss.f} {language:x4} own={Label(now[0])} fresh={Label(now[1])} registry={Label(now[2])} -> {Label(active)}\n");
        static string Label(Guid id) => known.Find(m => m.Data.Id == id)?.Name ?? id.ToString();
#endif
        return known.Find(m => m.Data.Id == active && m.Data.Language == language);
    }

    static void Probe(int language)
    {
        var probe = new Thread(() => { if (Create() is { } own) { fresh = Read(own, language); Marshal.FinalReleaseComObject(own); } }, 1 << 17) { IsBackground = true };
        probe.SetApartmentState(ApartmentState.STA);
        probe.Start();
    }

    static Guid Read(object? source, int language)
    {
        var category = keyboards;
        try { return source is IProfileManager manager && manager.GetActiveProfile(ref category, out var p) == 0 && p.Language == language ? p.Id : default; }
        catch (Exception e) when (e is COMException or InvalidCastException) { return default; }
    }

    public void Activate()
    {
        var p = Data;
        (Manager as IProfileManager)?.ActivateProfile(p.Type, p.Language, ref p.Class, ref p.Id, p.Layout, 0x20000004); // 套用到所有程式
    }

    static InputMethod From(Profile p)
    {
        if (p.Type == 2 || ((IProfiles)Manager!).GetLanguageProfileDescription(ref p.Class, p.Language, ref p.Id, out var name) != 0)
            return new(CultureInfo.GetCultureInfo(p.Language).DisplayName, Code(p.Language), p);
        string[] marks = ["注音注", "Bopomofo注", "速成速", "Quick速", "倉頡倉", "ChangJie倉", "拼音拼", "Pinyin拼", "嘸蝦米嘸", "Boshiamy嘸", "行列行", "大易易", "五筆五"];
        var match = marks.FirstOrDefault(k => name.Contains(k[..^1], StringComparison.OrdinalIgnoreCase));
        return new(name, match?[^1..] ?? name.Replace("微軟", "").Trim()[..1], p);
    }

    static string Code(int language)
    {
        try { return CultureInfo.GetCultureInfo(language).TwoLetterISOLanguageName.ToUpperInvariant() is var code && code == "EN" ? "A" : code; }
        catch (ArgumentException) { return "?"; }
    }

    // ───── Text Services Framework ─────

    [StructLayout(LayoutKind.Sequential)]
    public struct Profile { public int Type; public ushort Language; public Guid Class, Id, Category; public nint Substitute; public int Caps; public nint Layout; public int Flags; }

    [ComImport, Guid("71C6E74C-0F28-11D8-A82A-00065B84435C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IProfileManager
    {
        [PreserveSig] int ActivateProfile(int type, ushort language, ref Guid cls, ref Guid id, nint layout, int flags);
        void DeactivateProfile(); void GetProfile();
        [PreserveSig] int EnumProfiles(ushort language, out IEnumProfiles profiles);
        void ReleaseInputProcessor(); void RegisterProfile(); void UnregisterProfile();
        [PreserveSig] int GetActiveProfile(ref Guid category, out Profile profile);
    }

    [ComImport, Guid("71C6E74D-0F28-11D8-A82A-00065B84435C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumProfiles { void Clone(); [PreserveSig] int Next(int count, out Profile profile, out int fetched); }

    [ComImport, Guid("1F02B6C5-7842-4EE6-8A0B-9A24183A95CA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IProfiles
    {
        void Register(); void Unregister(); void AddLanguageProfile(); void RemoveLanguageProfile(); void EnumInputProcessorInfo();
        void GetDefaultLanguageProfile(); void SetDefaultLanguageProfile(); void ActivateLanguageProfile(); void GetActiveLanguageProfile();
        [PreserveSig] int GetLanguageProfileDescription(ref Guid cls, ushort language, ref Guid id, [MarshalAs(UnmanagedType.BStr)] out string name);
    }
}
