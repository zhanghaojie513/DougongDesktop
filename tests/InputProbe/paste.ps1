Add-Type @'
using System;
using System.Runtime.InteropServices;
public class K {
 [DllImport("user32.dll")] public static extern void keybd_event(byte k,byte s,uint f,UIntPtr e);
 [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
}
'@
$p=Get-Process InputProbe
[K]::SetForegroundWindow($p.MainWindowHandle)
Start-Sleep -Milliseconds 350
[K]::keybd_event(17,29,0,[UIntPtr]::Zero)
Start-Sleep -Milliseconds 100
[K]::keybd_event(86,47,0,[UIntPtr]::Zero)
[K]::keybd_event(86,47,2,[UIntPtr]::Zero)
Start-Sleep -Milliseconds 100
[K]::keybd_event(17,29,2,[UIntPtr]::Zero)
