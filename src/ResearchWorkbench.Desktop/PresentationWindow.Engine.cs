using ResearchWorkbench.Application;
using ResearchWorkbench.Domain;
using System.Text.Json;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ResearchWorkbench.Desktop;

public partial class PresentationWindow
{
    private Task<PresentationEngine?>? warmTask;
    private CancellationTokenSource? warmCancellation;
    private PresentationEngine? idleEngine;
    private DispatcherTimer? warmIdleTimer;
    private DateTime idleSince;
    private bool warmDisabled;
    private string warmDiagnostic="not started";
    private bool lastOpenWarm;
    private string? lastOpenSession;
    private Task? idleDisposal;
    private PresentationFileView? playingFile;
    private Task? playbackPreviewTask;
    private int previewGeneration;
    private readonly Dictionary<(string Hash,string Format,int Page),(BitmapImage? Image,string Notes)> slideCache=new();
    private readonly Queue<(string Hash,string Format,int Page)> slideOrder=new();

    private void BeginWarmup()
    {
        if(closing || warmDisabled || !PresentationEngine.Available || idleEngine!=null || warmTask!=null || idleDisposal is {IsCompleted:false})return;
        warmIdleTimer??=new DispatcherTimer{Interval=TimeSpan.FromSeconds(10)};
        if(!warmIdleTimer.IsEnabled)
        {
            warmIdleTimer.Tick-=WarmIdleTick;
            warmIdleTimer.Tick+=WarmIdleTick;
            warmIdleTimer.Start();
        }
        EngineHint.Text="播放引擎正在后台初始化；可继续管理演示资料。首次使用仍可能需要等待。";
        warmCancellation=new();
        warmTask=WarmCoreAsync(warmCancellation.Token);
    }
    private async Task<PresentationEngine?> WarmCoreAsync(CancellationToken token)
    {
        try
        {
            var result=await PresentationEngine.WarmAsync(token);
            idleSince=DateTime.UtcNow;
            warmDiagnostic="ready";
            if(!closing && engine==null)EngineHint.Text="播放引擎已就绪。动画、切换和内嵌媒体按 LibreOffice 兼容能力播放。";
            return result;
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){return null;}
        catch(Exception ex)
        {
            warmDiagnostic="warm start: "+ex.GetType().Name;warmDisabled=true;
            if(!closing)EngineHint.Text="后台初始化未完成，将按原放映方式加载。静态预览不播放动画。";
            return null;
        }
    }
    private async void WarmIdleTick(object? sender,EventArgs e)=>await ExpireWarmIdleAsync();
    private async Task ExpireWarmIdleAsync()
    {
        if(closing || idleDisposal is {IsCompleted:false} || DateTime.UtcNow-idleSince<TimeSpan.FromMinutes(3))return;
        if(idleEngine is {} idle)
        {
            idleEngine=null;
            idleDisposal=idle.DisposeAsync().AsTask();
            await idleDisposal;
            if(!closing && engine==null && warmTask==null)EngineHint.Text="播放引擎已空闲释放，下次使用时自动加载。";
        }
        if(warmTask is {IsCompleted:true} task)
        {
            warmTask=null;
            warmCancellation?.Dispose();warmCancellation=null;
            if(await task is {} prepared)
            {
                idleDisposal=prepared.DisposeAsync().AsTask();
                await idleDisposal;
                if(!closing && engine==null && warmTask==null)EngineHint.Text="播放引擎已空闲释放，下次使用时自动加载。";
            }
        }
    }
    private async Task<PresentationEngine?> TakeWarmAsync(CancellationToken token)
    {
        if(idleDisposal is {IsCompleted:false} release)await release.WaitAsync(token);
        if(idleEngine is {} idle)
        {
            idleEngine=null;
            if(idle.Alive)return idle;
            await idle.DisposeAsync();
        }
        BeginWarmup();
        if(warmTask is not {} task)return null;
        var result=await task.WaitAsync(token);
        if(ReferenceEquals(task,warmTask))
        {
            warmTask=null;warmCancellation?.Dispose();warmCancellation=null;
        }
        return result;
    }
    private async Task<(PresentationEngine Engine,JsonElement State)> OpenDocumentAsync(PresentationFileView file,IntPtr host,int width,int height,int startPage,CancellationToken token)
    {
        var warm=await TakeWarmAsync(token);
        if(warm!=null)
        {
            try
            {
                var state=await warm.OpenVerifiedAsync(library,file,host,width,height,startPage,token);
                lastOpenWarm=true;lastOpenSession=warm.SessionId;warmDiagnostic="warm document ready";
                return (warm,state);
            }
            catch(WorkbenchException){await warm.DisposeAsync();throw;}
            catch(OperationCanceledException){await warm.DisposeAsync();throw;}
            catch(Exception ex)
            {
                warmDiagnostic="warm open: "+ex.GetType().Name+" "+warm.Stage;
                warmDisabled=true;
                if(!closing)EngineHint.Text="后台复用未完成，将按原放映方式加载。";
                await warm.DisposeAsync();
                token.ThrowIfCancellationRequested();
            }
        }
        lastOpenWarm=false;
        var cold=await PresentationEngine.StartVerifiedAsync(library,file,host,width,height,token);
        lastOpenSession=cold.Engine.SessionId;
        try
        {
            if(host!=IntPtr.Zero && startPage>1 && startPage<=cold.State.GetProperty("count").GetInt32())
                return (cold.Engine,await cold.Engine.SendAsync(new{command="jump",page=startPage},token));
            return cold;
        }
        catch{await cold.Engine.DisposeAsync();throw;}
    }
    private async Task ReleaseDocumentAsync(PresentationEngine active,bool reuse=true)
    {
        if(active.Warm && active.Alive && !closing && !warmDisabled && reuse)
        {
            try
            {
                await active.UnloadAsync();
                if(!closing && idleEngine==null){idleEngine=active;idleSince=DateTime.UtcNow;warmDiagnostic="idle";EngineHint.Text="播放引擎已就绪。静态预览不播放动画。";return;}
            }
            catch(Exception ex){warmDiagnostic="warm unload: "+ex.GetType().Name+" "+active.Stage;warmDisabled=true;}
        }
        else if(active.Warm && !active.Alive)warmDiagnostic="warm process exited: "+active.Stage;
        await active.DisposeAsync();
    }
    private async Task CloseWarmupAsync()
    {
        warmIdleTimer?.Stop();
        warmCancellation?.Cancel();
        if(idleDisposal is {IsCompleted:false} release)await release;
        if(warmTask is {} pending)
        {
            warmTask=null;
            if(await pending is {} ready)await ready.DisposeAsync();
        }
        warmCancellation?.Dispose();warmCancellation=null;
        if(idleEngine is {} idle){idleEngine=null;await idle.DisposeAsync();}
        slideCache.Clear();slideOrder.Clear();
    }
    private async Task<(BitmapImage? Image,string Notes)> GetPreviewAsync(PresentationEngine active,PresentationFileView file,int page,CancellationToken token=default)
    {
        var key=(file.Sha256,file.Format,page);
        if(slideCache.TryGetValue(key,out var hit))return hit;
        var state=await active.SendAsync(new{command="preview",page},token);
        var result=(Image:LoadImage(active.PreviewPath(state)),Notes:state.TryGetProperty("notes",out var notes)?notes.GetString()??"":"");
        if(result.Image!=null && slideCache.TryAdd(key,result))
        {
            slideOrder.Enqueue(key);
            while(slideOrder.Count>64)slideCache.Remove(slideOrder.Dequeue());
        }
        return result;
    }
    private void DisplayPlaybackCache(PresentationFileView file,int page)
    {
        slideCache.TryGetValue((file.Sha256,file.Format,page),out var current);
        slideCache.TryGetValue((file.Sha256,file.Format,page+1),out var next);
        CurrentPreview.Source=current.Image;
        NextPreview.Source=page<slideCount?next.Image:null;
        Notes.Text=current.Image==null?"正在生成当前页预览…":string.IsNullOrWhiteSpace(current.Notes)?"（本页无备注或无法读取）":current.Notes;
    }
    private void RequestPlaybackImages()
    {
        previewGeneration++;
        if(playbackPreviewTask is not {IsCompleted:false})playbackPreviewTask=RefreshPlaybackImagesAsync();
    }
    private async Task RefreshPlaybackImagesAsync()
    {
        await Task.Yield();
        while(engine is {} active && playingFile is {} file && !ending)
        {
            int generation=previewGeneration,page=currentPage,count=slideCount;
            // Navigation and the current slide take precedence over speculative next-page render.
            while(commandBusy && active==engine && !ending)await Task.Delay(20);
            if(active!=engine || ending)return;
            if(generation!=previewGeneration)continue;
            try
            {
                var current=await GetPreviewAsync(active,file,page);
                if(active!=engine || ending)return;
                if(generation!=previewGeneration)continue;
                CurrentPreview.Source=current.Image;
                Notes.Text=string.IsNullOrWhiteSpace(current.Notes)?"（本页无备注或无法读取）":current.Notes;
                await Task.Yield();
                while(commandBusy && active==engine && !ending)await Task.Delay(20);
                if(active!=engine || ending)return;
                if(generation!=previewGeneration)continue;
                if(page<count)
                {
                    var next=await GetPreviewAsync(active,file,page+1);
                    if(active!=engine || ending)return;
                    if(generation!=previewGeneration)continue;
                    NextPreview.Source=next.Image;
                }
            }
            catch(Exception)
            {
                if(active==engine && generation==previewGeneration)
                    Notes.Text="静态预览暂时不可用，不影响继续放映。";
            }
            if(generation==previewGeneration)return;
        }
    }
}
