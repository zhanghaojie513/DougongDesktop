using AwA.Arc;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.UI;
class Probe : Application
{
    [STAThread] public static int Main(string[] args)
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        var app = new Probe();
        using var builder = AwAppBuilder.Create().UseGpuRenderer(false).ConfigureHost((h,_)=>app.RunProbe(h));
        return builder.RunApplication(app, []);
    }
    public override void Initialize() { ArcControls.Register(); ArcTheme.Register(); }
    public override void OnFrameworkInitializationCompleted()
    {
        ((DesktopApplicationLifetime)Lifetime!).MainWindow = new Window(new WindowOptions{Title="DGProbe",Size=new Size(640,400)}) {Content=new Surface()};
    }
    class Surface:Component
    {
        static void Accept(DragEvent e) {
            Console.WriteLine($"DRAG {e.Type}, files={e.Data.Files.Count} URIs={e.Data.Uris.Count}");
            e.Effect=DragDropEffects.Copy;
            if (e.Type=="drop" && (e.Data.Files.Any(f=>f.Path.EndsWith("sample file.txt"))||e.Data.Uris.Any(u=>u.LocalPath.EndsWith("sample file.txt"))))
                Console.WriteLine("PASS native drop");
        }
        protected override Node Build()=> new Div{Class="w-full h-full",OnDragEnter=Accept,OnDragOver=Accept,OnDrop=Accept, Children=[new AwA.Arc.Input{Id="entry",Placeholder="中文输入测试"}]};
    }
    void RunProbe(UIHost host)
    {
        ArcTheme.Attach(host.Root);
        var dispatcher=host.Dispatcher!;
        Task.Delay(1300).ContinueWith(_=>dispatcher.Post(Start));
        async void Start()
        {
            try {
                var cb=host.Root.Input.Clipboard!;
                const string expected="中文测试 📂 A B";
                await cb.SetTextAsync(expected);
                if(await cb.GetTextAsync()!=expected) throw new Exception("clipboard mismatch");
                Console.WriteLine("PASS native clipboard");
                var entry=Desc(host.Root.RootElement).OfType<InputElement>().First();
                entry.Focus();
                Console.WriteLine("INPUT READY");
                Task.Delay(12000).ContinueWith(_=>dispatcher.Post(Pick)).GetAwaiter();
            } catch(Exception ex){Fail(ex);}
        }
        async void Pick()
        {
            try {
                var entry=Desc(host.Root.RootElement).OfType<InputElement>().First();
                Console.WriteLine($"INPUT value={entry.Value}");
                if (Environment.GetEnvironmentVariable("IME")=="1"){((DesktopApplicationLifetime)Lifetime!).Shutdown(0);return;}
                var fs=host.Root.Platform.Files!;
                Console.WriteLine("PICK READY supported="+fs.IsSupported);
                var files=await fs.OpenFilesAsync(new(){Title="DGSelect", AllowMultiple=true});
                if(files.Count==0) throw new Exception("No selection");
                Console.WriteLine("PICK "+files[0].Path);
                if(!File.ReadAllText(files[0].Path).Equals("fixture"))throw new Exception("picker mismatch");
                Console.WriteLine("PASS native picker");
                dispatcher.Post(()=>((DesktopApplicationLifetime)Lifetime!).Shutdown(0));
            } catch(Exception ex){Fail(ex);}
        }
        void Fail(Exception e){Console.WriteLine(e); dispatcher.Post(()=>((DesktopApplicationLifetime)Lifetime!).Shutdown(1));}
    }
    static IEnumerable<Element> Desc(Element e){yield return e;foreach(var child in e.Children)foreach(var n in Desc(child))yield return n;}
}
