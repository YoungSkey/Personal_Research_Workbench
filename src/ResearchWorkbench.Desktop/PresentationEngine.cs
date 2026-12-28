using ResearchWorkbench.Application;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Interop;

namespace ResearchWorkbench.Desktop;

internal sealed class PresentationEngine : IAsyncDisposable
{
    private readonly SemaphoreSlim serial=new(1,1);
    private readonly string scratch;
    private Process? process;
    private bool closed;
    private volatile string stage="bridge-start";
    internal string Stage=>stage;
    internal string SessionId=>Path.GetFileName(scratch);
    private PresentationEngine(string scratch,bool warm=false){this.scratch=scratch;Warm=warm;}
    internal bool Warm {get;}
    internal bool Alive=>!closed && process is {HasExited:false};
    private string? preparedFile;
    public static string RuntimeDirectory=>Path.Combine(
        Path.GetDirectoryName(Environment.ProcessPath)??AppContext.BaseDirectory,"PresentationEngine");
    public static bool Available=>File.Exists(Path.Combine(RuntimeDirectory,"program","python.exe")) &&
        File.Exists(Path.Combine(RuntimeDirectory,"program","soffice.com"));

    private static PresentationEngine Create(bool warm=false)
    {
        if(!Available)throw new InvalidOperationException("未找到随包的 PresentationEngine 目录。");
        string dir=Path.Combine(Path.GetTempPath(),"RwbPpt-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return new(dir,warm);
    }

    private async Task<JsonElement> LaunchAsync(string resourceName,string[] args,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string script=Path.Combine(scratch,"bridge.py");
        using(var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ??throw new InvalidOperationException("播放组件缺失。"))
        using(var output=File.Create(script))
            await resource.CopyToAsync(output,token);
        var info=new ProcessStartInfo(Path.Combine(RuntimeDirectory,"program","python.exe"))
        {
            WorkingDirectory=scratch,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
        };
        foreach(var arg in new[]{script,scratch}.Concat(args))info.ArgumentList.Add(arg);
        foreach(var key in new[]{"SAL_DISABLESKIA","SAL_DISABLEGL","SAL_DISABLE_OPENCL","PYTHONUTF8"})
            info.Environment[key]="1";
        info.Environment["HTTP_PROXY"]="http://127.0.0.1:9";
        info.Environment["HTTPS_PROXY"]="http://127.0.0.1:9";
        info.Environment["NO_PROXY"]="127.0.0.1,localhost";
        info.Environment["PYTHONDONTWRITEBYTECODE"]="1";
        process=Process.Start(info)??throw new InvalidOperationException("无法启动播放引擎。");
        process.ErrorDataReceived+=(_,e)=>
        {
            if(e.Data is "RWB_STAGE engine-started" or "RWB_STAGE uno-connected" or "RWB_STAGE document-loaded" or "RWB_STAGE slide-ready" or "RWB_STAGE warm-ready" or "RWB_STAGE unload-start" or "RWB_STAGE document-closed" or "RWB_STAGE unload-ready" or "RWB_STAGE native-host" or "RWB_STAGE command-failed")
                stage=e.Data;
        };
        process.BeginErrorReadLine();
        try{return await ReadAsync(TimeSpan.FromSeconds(150),token);}
        catch(TimeoutException){StopProcess();throw new InvalidOperationException("播放引擎启动超时："+stage);}
        catch(OperationCanceledException){StopProcess();throw;}
    }

    // Kept for the established isolated engine regression and cold fallback.
    public static async Task<(PresentationEngine Engine,JsonElement State)> StartAsync(string file,IntPtr host,int width,int height,CancellationToken token=default)
    {
        var result=Create();
        try
        {
            var source=Path.Combine(result.scratch,"presentation"+Path.GetExtension(file));
            await Task.Run(()=>File.Copy(file,source),token);
            return (result,await result.LaunchLegacyAsync(source,host,width,height,token));
        }
        catch{await result.DisposeAsync();throw;}
    }
    private Task<JsonElement> LaunchLegacyAsync(string source,IntPtr host,int width,int height,CancellationToken token)
        =>LaunchAsync("ResearchWorkbench.PptBridge.py",[host.ToInt64().ToString(),width.ToString(),height.ToString(),source],token);

    internal static async Task<(PresentationEngine Engine,JsonElement State)> StartVerifiedAsync(IPresentationLibrary library,PresentationFileView item,IntPtr host,int width,int height,CancellationToken token)
    {
        var result=Create();
        try
        {
            var source=Path.Combine(result.scratch,"presentation."+item.Format);
            await library.CopyPresentationAsync(item.Id,source,token);
            return (result,await result.LaunchLegacyAsync(source,host,width,height,token));
        }
        catch{await result.DisposeAsync();throw;}
    }
    internal static async Task<PresentationEngine> WarmAsync(CancellationToken token)
    {
        var result=Create(true);
        try
        {
            var state=await result.LaunchAsync("ResearchWorkbench.PptWarmBridge.py",[],token);
            if(!state.GetProperty("ready").GetBoolean())throw new InvalidOperationException("预热失败。");
            return result;
        }
        catch{await result.DisposeAsync();throw;}
    }
    internal async Task<JsonElement> OpenVerifiedAsync(IPresentationLibrary library,PresentationFileView item,IntPtr host,int width,int height,int page,CancellationToken token)
    {
        if(!Warm || !Alive || preparedFile!=null)throw new InvalidOperationException("预热会话不可用。");
        var source=Path.Combine(scratch,"presentation-"+Guid.NewGuid().ToString("N")+"."+item.Format);
        await library.CopyPresentationAsync(item.Id,source,token);
        preparedFile=source;
        return await SendAsync(new{command="open",file=Path.GetFileName(source),host=host.ToInt64(),width,height,page},token,TimeSpan.FromSeconds(150));
    }
    internal async Task UnloadAsync()
    {
        if(!Warm || !Alive)throw new InvalidOperationException("预热会话不可用。");
        if(preparedFile is not {} source)return;
        await SendAsync(new{command="unload"},default,TimeSpan.FromSeconds(25));
        // The native filter can release a file handle shortly after close returns.
        // Do not abandon reuse or retain a private snapshot on a transient lock.
        for(int attempt=0;;attempt++)
        {
            try{File.Delete(source);preparedFile=null;break;}
            catch(IOException) when(attempt<20){await Task.Delay(100);}
            catch(UnauthorizedAccessException) when(attempt<20){await Task.Delay(100);}
        }
    }

    private async Task<JsonElement> ReadAsync(TimeSpan timeout,CancellationToken token=default)
    {
        var line=await process!.StandardOutput.ReadLineAsync().WaitAsync(timeout,token);
        if(line==null)throw new InvalidOperationException("播放引擎已退出。");
        using var json=JsonDocument.Parse(line);
        var state=json.RootElement;
        if(!state.GetProperty("ok").GetBoolean())throw new InvalidOperationException("无法完成 PPT 播放操作。");
        return state.Clone();
    }
    public async Task<JsonElement> SendAsync(object request,CancellationToken token=default,TimeSpan? timeout=null)
    {
        await serial.WaitAsync(token);
        try
        {
            if(closed || process==null || process.HasExited)throw new InvalidOperationException("播放会话已结束。");
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request)).WaitAsync(TimeSpan.FromSeconds(8),token);
            await process.StandardInput.FlushAsync().WaitAsync(TimeSpan.FromSeconds(8),token);
            return await ReadAsync(timeout??TimeSpan.FromSeconds(15),token);
        }
        catch(OperationCanceledException){StopProcess();throw;}
        catch(TimeoutException)
        {
            StopProcess();
            throw new InvalidOperationException("播放引擎无响应，已结束本次会话。");
        }
        finally{serial.Release();}
    }
    public string? PreviewPath(JsonElement state)
    {
        if(!state.TryGetProperty("preview",out var p))return null;
        string? name=p.GetString();
        if(name==null || !System.Text.RegularExpressions.Regex.IsMatch(name,@"^slide-[0-9]+\.png$"))return null;
        var path=Path.Combine(scratch,name);
        return File.Exists(path)?path:null;
    }
    private void StopProcess()
    {
        try{if(process is {HasExited:false})process.Kill(entireProcessTree:true);}
        catch(InvalidOperationException){}
        catch(System.ComponentModel.Win32Exception){}
    }
    public async ValueTask DisposeAsync()
    {
        await serial.WaitAsync();
        try
        {
            if(closed)return;
            closed=true;
            if(process is {HasExited:false})
            {
                try
                {
                    await process.StandardInput.WriteLineAsync("{\"command\":\"close\"}").WaitAsync(TimeSpan.FromSeconds(2));
                    await process.StandardInput.FlushAsync().WaitAsync(TimeSpan.FromSeconds(2));
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                }
                catch(Exception ex) when(ex is TimeoutException or IOException or InvalidOperationException){StopProcess();}
            }
            if(process is {HasExited:false})
            {
                StopProcess();
                try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));}
                catch(TimeoutException){}
                catch(InvalidOperationException){}
            }
            process?.Dispose();
            process=null;
            for(int attempt=0;attempt<6;attempt++)
            {
                try{if(Directory.Exists(scratch))Directory.Delete(scratch,true);break;}
                catch(IOException) when(attempt<5){await Task.Delay(200);}
                catch(UnauthorizedAccessException) when(attempt<5){await Task.Delay(200);}
                catch(IOException){break;}
                catch(UnauthorizedAccessException){break;}
            }
        }
        finally{serial.Release();}
    }
}

internal sealed class PresentationHost : HwndHost
{
    public IntPtr HostHandle {get;private set;}
    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        HostHandle=CreateWindowEx(0,"STATIC","",0x56000000,0,0,1,1,parent.Handle,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
        if(HostHandle==IntPtr.Zero)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return new HandleRef(this,HostHandle);
    }
    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        DestroyWindow(hwnd.Handle);HostHandle=IntPtr.Zero;
    }
    public (int Width,int Height) Pixels()
    {
        GetClientRect(HostHandle,out var r);
        return (Math.Max(1,r.Right),Math.Max(1,r.Bottom));
    }
    [StructLayout(LayoutKind.Sequential)] internal struct Rect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern IntPtr CreateWindowEx(int ex,string cls,string title,uint style,int x,int y,int w,int h,IntPtr parent,IntPtr menu,IntPtr instance,IntPtr param);
    [DllImport("user32.dll")]private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")]internal static extern bool GetClientRect(IntPtr hwnd,out Rect rect);
}

internal static class PresentationDisplays
{
    internal record Display(string Name,PresentationHost.Rect Bounds,bool Primary);
    private delegate bool MonitorCallback(IntPtr monitor,IntPtr dc,IntPtr rect,IntPtr data);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public PresentationHost.Rect Monitor,Work;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Device;
    }
    [DllImport("user32.dll")]private static extern bool EnumDisplayMonitors(IntPtr dc,IntPtr clip,MonitorCallback callback,IntPtr data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
    [DllImport("user32.dll")]private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int cx,int cy,uint flags);
    internal static Display[] List()
    {
        var result=new List<Display>();
        EnumDisplayMonitors(IntPtr.Zero,IntPtr.Zero,(h,_,_,_)=>
        {
            var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>(),Device=""};
            if(GetMonitorInfo(h,ref info))result.Add(new($"显示器 {result.Count+1} · {info.Monitor.Right-info.Monitor.Left}×{info.Monitor.Bottom-info.Monitor.Top}"+((info.Flags&1)!=0?"（主屏）":""),info.Monitor,(info.Flags&1)!=0));
            return true;
        },IntPtr.Zero);
        return result.ToArray();
    }
    internal static void Place(IntPtr window,Display display)
    {
        var r=display.Bounds;
        SetWindowPos(window,IntPtr.Zero,r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top,0x0014);
    }
}
