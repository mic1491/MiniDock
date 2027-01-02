using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace MiniDock;

/// <summary>叫出啟動台的全域快速鍵。用 Windows 的 RegisterHotKey 登記，不攔截鍵盤。</summary>
class Hotkey
{
    readonly nint hwnd;
    public bool Works { get; private set; }

    public Hotkey(nint hwnd, Action pressed)
    {
        this.hwnd = hwnd;
        HwndSource.FromHwnd(hwnd)!.AddHook((nint h, int msg, nint w, nint l, ref bool handled) =>
        {
            if (msg == 0x312) pressed();
            return 0;
        });
    }

    /// <summary>空字串 = 停用。組合鍵已被其他程式使用時 Works 為 false。</summary>
    public void Set(string keys)
    {
        UnregisterHotKey(hwnd, 1);
        Works = false;
        try
        {
            if (keys != "" && new KeyGestureConverter().ConvertFromInvariantString(keys) is KeyGesture g)
                Works = RegisterHotKey(hwnd, 1, (int)g.Modifiers | 0x4000, KeyInterop.VirtualKeyFromKey(g.Key)); // 0x4000：按住不放不會重複觸發
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or FormatException) { } // 設定檔內容不正確
    }

    /// <summary>請使用者按下新的組合鍵。取消則為 null，停用則為空字串。</summary>
    public string? Ask()
    {
        UnregisterHotKey(hwnd, 1); // 讓目前的組合鍵也能按進視窗裡
        string? result = null;
        var off = new Button { Content = "停用快速鍵", Padding = new(14, 6, 14, 6), HorizontalAlignment = HorizontalAlignment.Right, Focusable = false };
        var window = new Window
        {
            Title = "啟動台快速鍵", Width = 340, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, FontFamily = Look.Font,
            Content = new StackPanel { Margin = new(16), Children = { new TextBlock { Text = "請直接按下新的組合鍵，例如 Alt＋空白鍵。\n按 Esc 取消。", FontSize = 14, Margin = new(0, 0, 0, 14) }, off } },
        };
        off.Click += (_, _) => { result = ""; window.Close(); };
        window.Loaded += (_, _) => { window.Activate(); window.Focus(); };
        window.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None) { window.Close(); return; }
            if (key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.ImeProcessed) return;
            try { result = new KeyGestureConverter().ConvertToInvariantString(new KeyGesture(key, Keyboard.Modifiers)); window.Close(); }
            catch (NotSupportedException) { } // 至少要搭配 Ctrl、Alt 或 Win
        };
        window.ShowDialog();
        return result;
    }

    [DllImport("user32")] static extern bool RegisterHotKey(nint hwnd, int id, int modifiers, int key);
    [DllImport("user32")] static extern bool UnregisterHotKey(nint hwnd, int id);
}
