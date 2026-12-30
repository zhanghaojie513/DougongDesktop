Add-Type -AssemblyName System.Windows.Forms
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class Mouse {
 [DllImport("user32.dll")] public static extern void mouse_event(uint f,uint x,uint y,uint d,UIntPtr e);
 [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
 [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h,out RECT r);
 public struct RECT {public int l,t,r,b;}
 public static void Drag(IntPtr h){
 RECT r; GetWindowRect(h,out r);
 int x=(r.l+r.r)/2,y=(r.b+r.t)/2;
 Console.WriteLine("Drop at "+x+","+y);
 SetCursorPos(55,55);mouse_event(2,0,0,0,UIntPtr.Zero);
 new System.Threading.Thread(()=>{System.Threading.Thread.Sleep(400);
 for(int i=0;i<=40;i++){SetCursorPos(55+(x-55)*i/40,55+(y-55)*i/40);System.Threading.Thread.Sleep(35);}
 System.Threading.Thread.Sleep(400);mouse_event(4,0,0,0,UIntPtr.Zero);}).Start();
 }
}
'@
$f=New-Object Windows.Forms.Form
$f.StartPosition='Manual'
$f.Location=New-Object Drawing.Point(0,0)
$f.Size=New-Object Drawing.Size(120,110)
$f.TopMost=$true
$f.Show()
[Windows.Forms.Application]::DoEvents()
$data=New-Object Windows.Forms.DataObject
$data.SetData('FileDrop',[string[]]@((Resolve-Path 'sample file.txt').Path))
$f.add_MouseDown({
    $result=$f.DoDragDrop($data,[Windows.Forms.DragDropEffects]::Copy)
    Write-Host "Drag effect $result"
    $f.Close()
})
[Mouse]::Drag((Get-Process InputProbe).MainWindowHandle)
[Windows.Forms.Application]::Run($f)
