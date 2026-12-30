using System.Globalization;
using System.Runtime.InteropServices;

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
        try
        {
            if (Manager is IProfileManager manager && manager.GetActiveProfile(ref keyboards, out var p) == 0 && p.Language == language)
                return (From(p).Badge, native);
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { }
        return (Code(language), native);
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
        string[] known = ["注音注", "Bopomofo注", "速成速", "Quick速", "倉頡倉", "ChangJie倉", "拼音拼", "Pinyin拼", "嘸蝦米嘸", "Boshiamy嘸", "行列行", "大易易", "五筆五"];
        var match = known.FirstOrDefault(k => name.Contains(k[..^1], StringComparison.OrdinalIgnoreCase));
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
