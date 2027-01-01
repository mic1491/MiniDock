param($exe,$tag)
Add-Type -AssemblyName System.Drawing,System.Windows.Forms
Add-Type 'using System;using System.Collections.Generic;using System.Diagnostics;using System.Threading;using System.Runtime.InteropServices;public class U{[DllImport("user32")]public static extern bool SetCursorPos(int x,int y);[DllImport("user32")]static extern void mouse_event(int f,int x,int y,int d,int e);[DllImport("user32",CharSet=CharSet.Unicode)]static extern IntPtr FindWindow(string c,string t);[DllImport("user32")]static extern bool IsWindowVisible(IntPtr h);[DllImport("user32")]static extern bool GetWindowRect(IntPtr h,int[] r);[DllImport("user32")]static extern bool GetLayeredWindowAttributes(IntPtr h,out int k,out byte a,out int f);
public static List<string> log=new List<string>();static Stopwatch sw=Stopwatch.StartNew();static void L(string s){lock(log)log.Add(sw.ElapsedMilliseconds+"ms "+s);}
static string St(string c){var h=FindWindow(c,null);if(h==IntPtr.Zero||!IsWindowVisible(h))return "hidden";var r=new int[4];GetWindowRect(h,r);int k,f;byte a;bool ok=GetLayeredWindowAttributes(h,out k,out a,out f);return r[0]+","+r[1]+" alpha="+(ok?a.ToString():"255");}
delegate bool D(IntPtr h,IntPtr l);[DllImport("user32")]static extern bool EnumWindows(D d,IntPtr l);[DllImport("user32",CharSet=CharSet.Unicode)]static extern int GetClassName(IntPtr h,System.Text.StringBuilder s,int n);
static string Tips(){var o="";EnumWindows((h,l)=>{if(IsWindowVisible(h)){var s=new System.Text.StringBuilder(64);GetClassName(h,s,64);if(s.ToString()=="Xaml_WindowedPopupClass"){var r=new int[4];GetWindowRect(h,r);int k,f;byte al;bool ok=GetLayeredWindowAttributes(h,out k,out al,out f);o+=" "+string.Join(",",r)+" alpha="+(ok?al.ToString():"255");}}return true;},IntPtr.Zero);return o==""?"none":o;}
public static void Start(){new Thread(()=>{string p="",b="",q="";for(;;){var t=Tips();if(t!=q){L("   TIP "+t);q=t;}var n=St("TopLevelWindowForOverflowXamlIsland");if(n!=p){L("panel "+n);p=n;}n=St("Shell_TrayWnd");n=n.Substring(n.IndexOf(" ")+1);if(n!=b){L("   bar "+n);b=n;}Thread.Sleep(3);}}){IsBackground=true}.Start();}
public static void Click(int x,int y){SetCursorPos(x,y);Thread.Sleep(40);L("CLICK");mouse_event(2,0,0,0,0);Thread.Sleep(30);mouse_event(4,0,0,0,0);}
[DllImport("user32")]static extern void keybd_event(byte k,byte s,int f,IntPtr e);public static void Key(byte k){L("KEY "+k);keybd_event(k,0,0,IntPtr.Zero);keybd_event(k,0,2,IntPtr.Zero);}public static void Move(int x,int y){int cx=x-60;for(;cx<=x;cx+=10){SetCursorPos(cx,y);mouse_event(1,0,0,0,0);Thread.Sleep(15);}L("MOVED "+x+","+y);}
public static string Win(){var h=FindWindow(null,"MiniDock Video");if(h==IntPtr.Zero||!IsWindowVisible(h))return "gone";var r=new int[4];GetWindowRect(h,r);return r[0]+","+r[1]+" "+(r[2]-r[0])+"x"+(r[3]-r[1]);}
public static void Right(int x,int y){SetCursorPos(x,y);Thread.Sleep(600);mouse_event(8,0,0,0,0);Thread.Sleep(30);mouse_event(16,0,0,0,0);}
public static void Drag(int x,int y,int X,int Y){SetCursorPos(x,y);Thread.Sleep(200);mouse_event(2,0,0,0,0);Thread.Sleep(150);for(int i=1;i<=20;i++){SetCursorPos(x+(X-x)*i/20,y+(Y-y)*i/20);Thread.Sleep(20);}Thread.Sleep(100);mouse_event(4,0,0,0,0);Thread.Sleep(300);}
public static void Mark(string s){L("== "+s);}}'
$b=[System.Windows.Forms.Screen]::PrimaryScreen.Bounds; $frames=@()
function Cap { $i=New-Object Drawing.Bitmap $b.Width,$b.Height; [Drawing.Graphics]::FromImage($i).CopyFromScreen(0,0,0,0,$i.Size); ,$i }
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$d="$env:APPDATA\MiniDock"; mkdir $d -Force | Out-Null
$clip=(Resolve-Path clip.mp4).Path
@{HideTaskbar=$true;Pins=@($clip);AppsPinned=$true;DesktopPinned=$true;ClockPinned=$true;SystemPinned=$true} | ConvertTo-Json | Set-Content "$d\settings.json"
function Say($t){ "$tag $t" }
function Mem($t){ $proc.Refresh(); $c=$proc.TotalProcessorTime.TotalSeconds; Start-Sleep 3; $proc.Refresh(); Say ("$t mem=" + [int]($proc.WorkingSet64/1MB) + "MB private=" + [int]($proc.PrivateMemorySize64/1MB) + "MB cpu=" + [int](($proc.TotalProcessorTime.TotalSeconds-$c)/3*100) + "% of one core") }
$proc=Start-Process $exe -PassThru; Start-Sleep 8; Mem "idle"
[U]::Right(481,722); Start-Sleep -m 900; $frames+=Cap
$A=[System.Windows.Automation.AutomationElement]; $cond=New-Object System.Windows.Automation.AndCondition (New-Object System.Windows.Automation.PropertyCondition $A::NameProperty,"浮動播放"),(New-Object System.Windows.Automation.PropertyCondition $A::ProcessIdProperty,$proc.Id)
$e=$A::RootElement.FindFirst("Descendants",$cond); if(!$e){ Say "no menu item" } else { $r=$e.Current.BoundingRectangle; [U]::Click([int]($r.X+$r.Width/2),[int]($r.Y+$r.Height/2)) }
[U]::SetCursorPos(200,300); Start-Sleep 3; Say ("opened " + [U]::Win()); $frames+=Cap; Mem "playing"
if([U]::Win() -ne "gone"){
 $q=[U]::Win() -split "[, x]"; $x=[int]$q[0]; $y=[int]$q[1]; $w1=[int]$q[2]; $h1=[int]$q[3]; $cx=$x+[int]($w1/2); $cy=$y+[int]($h1/2)
 [U]::Move($cx,$cy); Start-Sleep -m 700; $frames+=Cap
 [U]::Drag($cx,$cy,$cx-$x+20,$cy-$y+48); Say ("dragged to 20,48 -> " + [U]::Win())
 $q=[U]::Win() -split "[, x]"; $x=[int]$q[0]; $y=[int]$q[1]; $w1=[int]$q[2]; $h1=[int]$q[3]
 [U]::Drag($x+$w1-4,$y+$h1-4,$x+$w1+146,$y+$h1+40); Say ("corner +150 -> " + [U]::Win()); $frames+=Cap
 $q=[U]::Win() -split "[, x]"; $x=[int]$q[0]; $y=[int]$q[1]; $w1=[int]$q[2]; $h1=[int]$q[3]
 [U]::Click($x+[int]($w1*0.7),$y+$h1-21); Start-Sleep -m 900; $frames+=Cap
 [U]::Click($x+200,$y+100); Start-Sleep -m 600; $p1=Cap; Start-Sleep 1; $p2=Cap; $n=0; for($k=0;$k -lt 300;$k++){ $u=$x+40+$k; if($p1.GetPixel($u,$y+80) -ne $p2.GetPixel($u,$y+80)){$n++} }; Say "paused: changed pixels $n"
 [U]::Click($x+200,$y+100); Start-Sleep -m 600; $p1=Cap; Start-Sleep 1; $p2=Cap; $n=0; for($v=20;$v -lt 220;$v+=10){for($k=0;$k -lt 400;$k+=5){ if($p1.GetPixel($x+40+$k,$y+$v) -ne $p2.GetPixel($x+40+$k,$y+$v)){$n++} }}; Say "resumed: changed pixels $n"
 [U]::Drag($x+100,$y+100,$x+150,$y+400); Say ("dragged to middle -> " + [U]::Win()); $q=[U]::Win() -split "[, x]"; $x=[int]$q[0]; $y=[int]$q[1]
 [U]::Drag($x+4,$y+4,$x+300,$y+170); Say ("top-left corner in -> " + [U]::Win()); $q=[U]::Win() -split "[, x]"; $x=[int]$q[0]; $y=[int]$q[1]; $w1=[int]$q[2]
 [U]::Click($x+$w1-21,$y+21); Start-Sleep 2; Say ("closed " + [U]::Win()); Mem "after"; $frames+=Cap
}
[U]::log|%{"$tag $_"}
Stop-Process $proc -Force
$w=512;$h=384;$sheet=New-Object Drawing.Bitmap ($w*2),($h*3);$g=[Drawing.Graphics]::FromImage($sheet);for($k=0;$k -lt $frames.Count;$k++){$g.DrawImage($frames[$k],($k%2)*$w,[int][math]::Floor($k/2)*$h,$w,$h)}
$m=New-Object IO.MemoryStream;$sheet.Save($m,[Drawing.Imaging.ImageFormat]::Jpeg);$t=[Convert]::ToBase64String($m.ToArray());for($k=0;$k -lt $t.Length;$k+=4000){"IMG $tag "+$t.Substring($k,[math]::Min(4000,$t.Length-$k))}
Get-Content "$d\crash.log" -ea 0 | select -First 5

Get-Content "$env:TEMP\diag.log" -ea 0 | select -First 50
