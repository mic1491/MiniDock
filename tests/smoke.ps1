# 實際操作 MiniDock 的主要功能並量測記憶體。會改動桌面與設定，只在 GitHub 的測試機上執行。
param([string]$Exe, [string]$Shots = 'shots')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing, System.Windows.Forms, UIAutomationClient, UIAutomationTypes
Add-Type @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text; using System.Threading;
public static class U {
  delegate bool Each(IntPtr h, IntPtr l);
  [DllImport("user32")] static extern bool EnumWindows(Each e, IntPtr l);
  [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
  [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string c, string t);
  [DllImport("user32")] static extern bool GetWindowRect(IntPtr h, int[] r);
  [DllImport("user32")] static extern bool GetLayeredWindowAttributes(IntPtr h, out int k, out byte a, out int f);
  [DllImport("user32")] static extern bool SetCursorPos(int x, int y);
  [DllImport("user32")] static extern void mouse_event(int f, int x, int y, int d, IntPtr e);
  [DllImport("user32")] static extern void keybd_event(byte k, byte s, int f, IntPtr e);
  public static string[] Windows(int pid) {
    var list = new List<string>();
    EnumWindows((h, l) => { int p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) { var s = new StringBuilder(99); GetWindowText(h, s, 99); list.Add(s.ToString()); } return true; }, IntPtr.Zero);
    return list.ToArray();
  }
  // 看得見（包含沒有被設成全透明）的系統視窗
  public static bool Shown(string type) { var h = FindWindow(type, null); int k, f; byte a; return h != IntPtr.Zero && IsWindowVisible(h) && !(GetLayeredWindowAttributes(h, out k, out a, out f) && a == 0); }
  public static int[] Bounds(IntPtr h) { var r = new int[4]; GetWindowRect(h, r); return r; }
  public static void Click(int x, int y, bool right) { SetCursorPos(x - 3, y); Thread.Sleep(60); SetCursorPos(x, y); Thread.Sleep(right ? 600 : 120); mouse_event(right ? 8 : 2, 0, 0, 0, IntPtr.Zero); Thread.Sleep(40); mouse_event(right ? 16 : 4, 0, 0, 0, IntPtr.Zero); }
  public static void Key(byte k) { keybd_event(k, 0, 0, IntPtr.Zero); keybd_event(k, 0, 2, IntPtr.Zero); }
}
'@
mkdir $Shots -Force | Out-Null
$script:failed = @()
$screen = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$auto = [System.Windows.Automation.AutomationElement]
$dock = "$env:APPDATA\MiniDock"

function Check($name, $ok, $detail = '') { if (!$ok) { $script:failed += $name }; "$(if ($ok) { '[通過]' } else { '[失敗]' }) $name $detail" }
function Shot($name) { $i = New-Object Drawing.Bitmap $screen.Width, $screen.Height; $g = [Drawing.Graphics]::FromImage($i); $g.CopyFromScreen(0, 0, 0, 0, $i.Size); $i.Save("$pwd\$Shots\$name.png"); $g.Dispose(); $i.Dispose() }
function Until($what, $seconds = 4) { $end = (Get-Date).AddSeconds($seconds); do { if (& $what) { return $true }; Start-Sleep -m 60 } while ((Get-Date) -lt $end); $false }
function Count { [U]::Windows($p.Id).Count }
function Find($name) {
  $both = New-Object System.Windows.Automation.AndCondition (New-Object System.Windows.Automation.PropertyCondition $auto::NameProperty, $name), (New-Object System.Windows.Automation.PropertyCondition $auto::ProcessIdProperty, $p.Id)
  $auto::RootElement.FindFirst('Descendants', $both)
}
function Press($name) { $e = Find $name; if (!$e) { return $false }; $r = $e.Current.BoundingRectangle; [U]::Click($r.X + $r.Width / 2, $r.Y + $r.Height / 2, $false); $true }
function Aside { [U]::Click(6, $screen.Height / 2, $false) }
function Private { $p.Refresh(); [int]($p.PrivateMemorySize64 / 1MB) }
# 打開再關上一個面板；視窗數要先增加、再回到原本的數量
function Panel($name, $open) {
  $before = Count
  if (!(& $open)) { return '找不到按鈕' }
  if (!(Until { (Count) -gt $before })) { return '沒有打開' }
  Start-Sleep -m 350
  if ($script:shoot) { Shot $name }
  [U]::Key(27); Start-Sleep -m 150
  if ((Count) -gt $before) { Aside }
  if (!(Until { (Count) -le $before })) { return '沒有關上' }
}

mkdir $dock -Force | Out-Null
'test' | Set-Content "$env:USERPROFILE\Desktop\smoke.txt"
@{ Pins = @('minidock:apps'); AppsPinned = $true; DesktopPinned = $true; ClockPinned = $true; SystemPinned = $true; AutoUpdate = $false; HideTaskbar = $true; BoxesOn = $true } | ConvertTo-Json | Set-Content "$dock\settings.json"
$note = Start-Process notepad -PassThru
$p = Start-Process $Exe -PassThru
$null = $p.Handle # 之後才讀得到結束代碼
Check '啟動' (Until { $w = [U]::Windows($p.Id); ($w -contains 'MiniDock') -and ($w -contains 'MiniDock Menu Bar') -and ($w -contains 'MiniDock Box') } 20) ([U]::Windows($p.Id) -join ', ')
Start-Sleep 6
Shot '啟動'
Check '隱藏工作列' (![U]::Shown('Shell_TrayWnd'))
$work = [System.Windows.Forms.SystemInformation]::WorkingArea
Check '保留上下空間' ($work.Top -gt 0 -and $work.Bottom -lt $screen.Height - 40) "$work"

$cpu = $p.TotalProcessorTime.TotalSeconds; Start-Sleep 5; $p.Refresh()
$cpu = [int](($p.TotalProcessorTime.TotalSeconds - $cpu) / 5 * 100)
Check '閒置 CPU' ($cpu -le 20) "$cpu% 單核心"
"[數字] 啟動後：工作集 $([int]($p.WorkingSet64 / 1MB)) MB，私有 $(Private) MB"

$script:shoot = $true
foreach ($name in '視窗', '前往', '桌面', '系統監測', '天氣', '輸入法', '音量', '藍牙', '網路', '控制中心') { $problem = Panel $name { Press $name }; Check "選單：$name" (!$problem) $problem }
$icon = [int]($screen.Width / 2 - 31), [int]($screen.Height - 46) # Dock 上有兩個圖示，第一個是「應用程式」
$launcher = { [U]::Click($icon[0], $icon[1], $false); $true }
$problem = Panel '啟動台' $launcher; Check '啟動台' (!$problem) $problem
$null = Press '隱藏的圖示'; Check '隱藏的圖示：打開' (Until { [U]::Shown('TopLevelWindowForOverflowXamlIsland') }); Start-Sleep -m 600; Shot '隱藏的圖示'
$null = Press '隱藏的圖示'; Check '隱藏的圖示：關上' (Until { ![U]::Shown('TopLevelWindowForOverflowXamlIsland') })
Check '工作列仍然隱藏' (![U]::Shown('Shell_TrayWnd'))

# 反覆開關，看記憶體會不會一直增加
$script:shoot = $false
$marks = @()
foreach ($round in 1..3) {
  foreach ($i in 1..4) { foreach ($name in '控制中心', '系統監測') { $problem = Panel $name { Press $name }; if ($problem) { Check "反覆開關：$name" $false $problem } }; $problem = Panel '啟動台' $launcher; if ($problem) { Check '反覆開關：啟動台' $false $problem } }
  Start-Sleep 2; $marks += Private
}
Check '反覆開關的記憶體' ($marks[2] - $marks[1] -le 15) "每 12 次後：$($marks -join ' → ') MB"
$p.Refresh(); "[數字] 使用後：工作集 $([int]($p.WorkingSet64 / 1MB)) MB，私有 $(Private) MB"

# 從右鍵選單結束：程式正常關閉，工作列要回來
[U]::Click($icon[0], $icon[1], $true); Start-Sleep -m 700; Shot '右鍵選單'
Check '按下結束' (Press '結束 MiniDock')
Check '正常結束' ($p.WaitForExit(10000) -and $p.ExitCode -eq 0) "結束代碼 $($p.ExitCode)"
Check '還原工作列' (Until { [U]::Shown('Shell_TrayWnd') })
Start-Sleep -m 500; Shot '結束後'
Check '沒有當掉紀錄' (!(Test-Path "$dock\crash.log")) (Get-Content "$dock\crash.log" -ea 0 | Select-Object -First 8 | Out-String)
if (!$p.HasExited) { Stop-Process $p -Force }
Stop-Process $note -ea 0
if ($failed) { throw "$($failed.Count) 項失敗：$($failed -join '、')" }
'全部通過'
