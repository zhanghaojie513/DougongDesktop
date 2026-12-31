using AwAUI;
using AwAUI.Platform;
using AwAUI.Desktop;
using AwAUI.UI;
using DougongDesktop.App.Platform;
class Probe:Application {
    [STAThread] public static int Main(string[] args){
        using var builder=AwAppBuilder.Create().UseAppId("com.dougong.desktop.probevoice").UseGpuRenderer(false).ConfigureHost((h,_)=>Start(h));
        return builder.RunApplication(new Probe(),[]);
    }
    public override void Initialize(){}
    public override void OnFrameworkInitializationCompleted(){
        ((DesktopApplicationLifetime)Lifetime!).MainWindow=new Window(new WindowOptions{Title="DouGong permissions test",Size=new Size(440,180)}){Content=new Label()};
    }
    class Label:Component{protected override Node Build()=>new Div{Children=[new Text("斗拱 · 系统通知和录音测试")]};}
    static void Start(UIHost host){
        var d=host.Dispatcher!;
        Task.Delay(700).ContinueWith(_=>d.Post(Check));
        async void Check(){
            var svc=OperatingSystem.IsMacOS()?new DougongDesktop.AwAFrontend.MacNotifications():host.Window.Notifications;
            try{
                if(svc!=null){
                    Console.WriteLine("Query "+svc.GetType().Name);
                    var p=await svc.GetPermissionAsync();
                    Console.WriteLine("Notification status "+p);
                    if(p==NotificationPermission.NotDetermined && Environment.GetEnvironmentVariable("ASK")=="1"){
                        p=await svc.RequestPermissionAsync();
                        Console.WriteLine("Notification after request "+p);
                    }
                    if(p==NotificationPermission.Granted){
                        var id=await svc.ShowAsync(new NotificationRequest{Title="斗拱",Body="系统通知测试"});
                        Console.WriteLine("Notification accepted "+(id!=null));
                    }
                }else Console.WriteLine("No notification service");
            }catch(Exception e){Console.WriteLine("Notification error "+e.Message);}
            try{
                if(Environment.GetEnvironmentVariable("AUDIO")=="1"){
                    using var rec=new VoiceAudioRecorder();
                    var level=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    int frames=0;
                    rec.ErrorOccurred+=err=>{Console.WriteLine("Recorder error "+err);level.TrySetResult(false);};
                    rec.LevelUpdated+=(v,t)=>{Interlocked.Increment(ref frames);level.TrySetResult(true);};
                    var err=await rec.StartAsync();
                    Console.WriteLine("Start "+(err??"OK"));
                    if(err==null && await level.Task.WaitAsync(TimeSpan.FromSeconds(45))){
                        await Task.Delay(1300);
                        var result=await rec.StopAndReadWavAsync();
                        Console.WriteLine($"Frames={frames} bytes={result.WavBytes?.Length} error={result.Error} active={rec.IsRecording}");
                        if(result.WavBytes is {} b)Array.Clear(b);
                        Console.WriteLine("Restart "+(await rec.StartAsync()??"OK"));
                        await Task.Delay(500);
                        rec.Cancel();
                        Console.WriteLine("Cancel active="+rec.IsRecording);
                    }
                }
            }catch(Exception e){Console.WriteLine("Capture error "+e.Message);}
            await Task.Delay(1500);
            Environment.Exit(0);
        }
    }
}
