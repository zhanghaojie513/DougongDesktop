Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public class NativeDialog {
  public delegate bool Visitor(IntPtr hwnd, IntPtr param);
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr w,Visitor v,IntPtr p);
  [DllImport("user32.dll")] static extern IntPtr FindWindow(string c,string title);
  [DllImport("user32.dll")] static extern int GetClassName(IntPtr w,StringBuilder s,int len);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h,uint msg,IntPtr w,string text);
  [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h,uint msg,IntPtr w,IntPtr l);
  public static void Select(string file){
    var w=FindWindow("#32770","DGSelect");
    if(w==IntPtr.Zero) throw new Exception("no picker");
    EnumChildWindows(w,(h,p)=>{
      var s=new StringBuilder(100);
      GetClassName(h,s,100);
      if(s.ToString()=="Edit"){
        Console.WriteLine("Selected fixture via edit");
        SendMessage(h,12,IntPtr.Zero,file);
        System.Threading.Thread.Sleep(600);
        PostMessage(w,273,(IntPtr)1,IntPtr.Zero);
        return false;
      }
      return true;
    },IntPtr.Zero);
  }
}
'@
[NativeDialog]::Select((Resolve-Path 'sample file.txt').Path)
