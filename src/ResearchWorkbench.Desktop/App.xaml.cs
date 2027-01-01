global using System.IO;
global using System.Windows;
global using ResearchWorkbench.Application;
global using ResearchWorkbench.Domain;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using ResearchWorkbench.Infrastructure;

namespace ResearchWorkbench.Desktop;

public partial class App : System.Windows.Application
{
    public static bool IsDark {get; private set;}
    private IWorkspace? library;
    private ApprovedFetch? client;
    private IAudit? audit;
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool trial = AppContext.TryGetSwitch("ResearchWorkbench.Trial",out var enabled) && enabled;
        bool sample = e.Args.Contains("--sample") || (trial && !e.Args.Contains("--personal"));
        if (!sample && e.Args.Contains("--smoke")) { Shutdown(2); return; }
        bool smoke = sample && e.Args.Contains("--smoke");
        if(smoke && e.Args.Contains("--check-ppt-ui"))
        {
            ShutdownMode=ShutdownMode.OnExplicitShutdown;
            ApplyAppearance(0);
            Shutdown(await PresentationWindow.RunUiSmokeAsync());
            return;
        }
        if(smoke && e.Args.Contains("--check-ppt-engine"))
        {
            Shutdown(await PresentationSmoke.RunAsync(e.Args));
            return;
        }
        string data = smoke ? Path.GetFullPath("artifacts/smoke") :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ResearchWorkbench");
        var paths = Locations.ForUser(data, sample);
        if(smoke)Directory.CreateDirectory(data);
        try
        {
            if (!sample)
            {
                var pointer = Path.Combine(paths.Home, "library.txt");
                if (File.Exists(pointer)) paths = paths with { Library = await File.ReadAllTextAsync(pointer) };
                else
                {
                    if (!Notice.Ask(null,$"在以下位置新建空白资料库？\n{paths.Library}\n本版仅供试用，请勿迁入日常资料。", "创建资料库","创建资料库",NoticeKind.Confirmation)) { Shutdown(); return; }
                }
            }
            audit = new LocalAudit(paths);
            bool rejected;
            try { (library,rejected) = await Library.OpenConfiguredAsync(paths, allowUpgrade:sample); }
            catch (WorkbenchException ex) when (!sample && ex.Code == Failure.UpgradeRequired)
            {
                if (!Notice.Ask(null,$"是否升级此资料库？\n{paths.Library}\n升级前会保存数据库快照，快照不含附件。请先另存整库备份，旧版程序将无法打开升级后的库。",
                    "升级资料库","升级资料库",NoticeKind.Warning))
                { Shutdown(); return; }
                (library,rejected) = await Library.OpenConfiguredAsync(paths, allowUpgrade:true);
            }
            audit.Record(EventName.Started);
            string? runtime = null;
            try
            {
                if (!sample || !e.Args.Contains("--no-webview"))
                    runtime = CoreWebView2Environment.GetAvailableBrowserVersionString();
            }
            catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or DllNotFoundException or System.Runtime.InteropServices.COMException)
            { runtime=null; }
            if(string.IsNullOrWhiteSpace(runtime))
            {
                runtime=null;
                audit.Record(EventName.RuntimeMissing, Failure.RuntimeMissing);
            }
            ApplyAppearance(0);
            AccessPolicy policy;
            try { policy=PolicyLoader.Load(Path.Combine(AppContext.BaseDirectory,"sites.json"),sample); }
            catch(Exception ex) when (ex is IOException or WorkbenchException or System.Text.Json.JsonException)
            { policy=new([]); audit.Record(EventName.Error,Failure.PolicyDenied); }
            byte[]? demo=sample?await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory,"Samples","B","paper.pdf")):null;
            client=new ApprovedFetch(policy,demo==null?null:new SampleSource(demo),smoke?new OfflineArxiv(demo!):null);
            var window = new MainWindow(library,audit,runtime,policy,client,demo);
            MainWindow = window;
            window.Closed += (_, _) => Shutdown();
            if(smoke && e.Args.Contains("--check-097-trash"))
            {
                window.ShowActivated=false;window.ShowInTaskbar=false;
                window.WindowStartupLocation=WindowStartupLocation.Manual;
                window.Left=-16000;window.Top=-16000;
            }
            window.Show();
            await window.StartAsync(smoke && e.Args.Contains("--reopen"));
            await window.ShowLibraryStatusAsync(rejected);
            if (smoke) await window.SmokeAsync(e.Args);
        }
        catch (Exception ex)
        {
            var cause = ex is WorkbenchException error ? error.Code : Failure.WriteFailed;
            audit?.Record(EventName.Error, cause);
            if (smoke)
            {
                Directory.CreateDirectory(data);
                await File.WriteAllTextAsync(Path.Combine(data, "error.txt"), ex.GetType().Name+" "+cause+"\n"+
                    string.Join("\n",new System.Diagnostics.StackTrace(ex,false).GetFrames()
                        .Select(frame=>frame.GetMethod()).Where(m=>m?.DeclaringType?.Namespace?.StartsWith("ResearchWorkbench.")==true)
                        .Select(m=>m!.DeclaringType!.Name+"."+m.Name)));
            }
            else
            {
                string message=cause switch
                {
                    Failure.LibraryBusy => "资料库正在使用，请切回已打开的窗口。",
                    Failure.SchemaTooNew => "资料库版本较新。请使用兼容版本打开。",
                    _ => "无法打开资料库。请检查空间、目录权限和资料库完整性。"
                };
                try { Notice.Inform(null,message,"无法启动个人科研工作台",NoticeKind.Warning); }
                catch(Exception) { MessageBox.Show(message,"个人科研工作台",MessageBoxButton.OK,MessageBoxImage.Error); }
            }
            Shutdown(1);
        }
    }
    public static void ApplyAppearance(int choice)
    {
        var resources=Current.Resources;
        bool dark=choice==1 || (choice==2 && Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is 0);
        IsDark=dark;
#pragma warning disable WPF0001
        Current.ThemeMode=dark?System.Windows.ThemeMode.Dark:System.Windows.ThemeMode.Light;
#pragma warning restore WPF0001
        foreach(var (key,light,night) in new[]{
            ("OnAccent","#FFFFFF","#18233D"),("Surface","#FFFFFF","#111A2B"),("Canvas","#F5F7FC","#19243A"),("Top","#EEF4FF","#101A2C"),
            ("Tint","#EAF0FF","#2B405F"),("PanelSoft","#F5F7FC","#19243A"),("Selection","#EAF0FF","#2B405F"),
            ("Glass","#E6F4F8FF","#E6152034"),("GlassBorder","#B8C8E6","#465673"),
            ("Ink","#18233D","#F5F8FF"),("Accent","#386AF4","#9BB8FF"),
            ("Link","#2955D9","#9BB8FF"),("Muted","#53627A","#B0BDD2"),("Line","#D4DCEA","#465673"),
            ("Rule","#E6EAF2","#33415B"),("Good","#087961","#66DFC1"),("Warn","#915511","#FFCE83"),
            ("Danger","#B53048","#FF95A4")})
            resources[key]=SystemParameters.HighContrast?key switch
            {
                "Top" or "Canvas" or "Surface" or "Tint" or "PanelSoft" or "Selection" or "Glass" or "GlassBorder"=>SystemColors.WindowBrush,
                "Accent" or "Danger"=>SystemColors.HighlightBrush,
                "OnAccent"=>SystemColors.HighlightTextBrush,
                _=>SystemColors.WindowTextBrush
            }:new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark?night:light));
    }
    protected override void OnExit(ExitEventArgs e)
    {
        client?.Dispose();
        library?.Dispose();
        audit?.Record(EventName.Closed);
        audit?.Dispose();
        base.OnExit(e);
    }
}
