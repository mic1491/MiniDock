Add-Type -AssemblyName System.Drawing
Get-CimInstance Win32_SoundDevice | %{"new sound: $($_.Name)"}; Get-CimInstance Win32_VideoController | %{"new video: $($_.Name)"}; "new audiosrv: $((Get-Service Audiosrv).Status)"
function Shot { $i=New-Object Drawing.Bitmap 300,160; [Drawing.Graphics]::FromImage($i).CopyFromScreen(200,160,0,0,$i.Size); ,$i }
function Run($audio){ foreach($f in 'clip.mp4','silent.mp4','silent.wmv'){ foreach($m in 'soft','hard'){ foreach($s in 'plain','scrub'){
  if($s -eq 'scrub' -and $f -ne 'silent.mp4'){continue}
  $o="$pwd\o.txt"; Remove-Item $o -ea 0; $p=Start-Process vpout\vp.exe $m,"$pwd\$f",$o,$s -PassThru; Start-Sleep 4; $x=Shot; Start-Sleep 1; $y=Shot; Start-Sleep -m 500
  $c=@{};$n=0; for($i=0;$i -lt 300;$i+=6){for($j=0;$j -lt 160;$j+=8){$c[$x.GetPixel($i,$j).ToArgb()]=1; if($x.GetPixel($i,$j) -ne $y.GetPixel($i,$j)){$n++}}}
  "new audio=$audio $f $m $s colors=$($c.Count) moving=$n $(Get-Content $o -ea 0)"; Stop-Process $p -Force } } } }
Run ((Get-Service Audiosrv).Status)
