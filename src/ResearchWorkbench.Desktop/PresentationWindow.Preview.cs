using ResearchWorkbench.Application;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ResearchWorkbench.Desktop;

public partial class PresentationWindow
{
    private sealed class InlinePreviewPage(int number) : INotifyPropertyChanged
    {
        public int Number {get;}=number;
        public string Label=>$"第 {Number} 页";
        private ImageSource? image;
        public ImageSource? Image {get=>image;set{image=value;Changed();}}
        internal string Notes="";
        internal bool Attempted,Evicted;
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Changed([CallerMemberName]string? name=null)=>PropertyChanged?.Invoke(this,new(name));
    }

    private InlinePreviewPage[] previewPages=[];
    private CancellationTokenSource? previewCancellation;
    private Task? previewTask;
    private readonly SemaphoreSlim previewSignal=new(0,1);
    private readonly Queue<InlinePreviewPage> previewCache=new();
    private string? previewId;
    private int previewBudget;
    private bool previewOpening,previewStopRequested,previewAwaitingEngine;
    private bool PreviewActive=>previewOpening || previewCancellation is {IsCancellationRequested:false};

    private void ResetPreviewFor(string? id)
    {
        if(previewId==id)return;
        previewId=id;
        previewStopRequested=true;SignalPreview();
        if(previewAwaitingEngine)previewCancellation?.Cancel();
        ClearPreview();
    }
    private void ClearPreview()
    {
        previewPages=[];previewCache.Clear();previewBudget=0;
        PreviewPages.ItemsSource=null;
        StaticPreview.Source=null;StaticNotes.Text="";
        PreviewPlaceholder.Text="点击加载静态预览";
        PreviewPlaceholder.Visibility=Visibility.Visible;
        PreviewPlaceholderIcon.Visibility=Visibility.Visible;
        PreviewStatus.Text="静态预览不播放动画。";
    }
    private void SignalPreview()
    {
        if(previewSignal.CurrentCount==0)previewSignal.Release();
    }
    private async void PreviewClick(object sender,RoutedEventArgs e)=>await BeginPreviewAsync();
    internal async Task BeginPreviewAsync()
    {
        if(PreviewActive || busy || closing || Selected is not {Trashed:false} file || !PresentationEngine.Available)return;
        previewOpening=true;
        UpdateButtons();
        try
        {
            await StopPreviewAsync();
            if(closing || Selected?.Id!=file.Id || busy)return;
            previewId=file.Id;
            ClearPreview();
            PreviewPlaceholder.Text="正在启动预览引擎…";
            PreviewStatus.Text="首次启动可能需要一些时间；可以取消，不影响资料或放映。";
            var cancellation=new CancellationTokenSource();
            previewCancellation=cancellation;previewStopRequested=false;
            previewTask=RunPreviewAsync(file,cancellation);
        }
        finally{previewOpening=false;UpdateButtons();}
    }
    private async void CancelPreviewClick(object sender,RoutedEventArgs e)
    {
        await StopPreviewAsync();
        if(!closing && !busy && engine==null)PreviewStatus.Text="预览已取消，可重新加载，或直接开始放映。";
        UpdateButtons();
    }
    private async Task StopPreviewAsync()
    {
        previewStopRequested=true;SignalPreview();
        if(previewAwaitingEngine)previewCancellation?.Cancel();
        if(previewTask is {} task)
        {
            if(await Task.WhenAny(task,Task.Delay(8000))!=task)previewCancellation?.Cancel();
            await task;
        }
    }
    private void MorePreviewClick(object sender,RoutedEventArgs e)
    {
        previewBudget=Math.Min(24,previewBudget+8);
        SignalPreview();
    }
    private void PreviewPageChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!initialized)return;
        if(PreviewPages.SelectedItem is InlinePreviewPage page)
        {
            if(page.Evicted){page.Evicted=false;page.Attempted=false;}
            previewBudget=Math.Max(previewBudget,4);
            ShowStaticPage(page);
            SignalPreview();
        }
        UpdateButtons();
    }
    private void ShowStaticPage(InlinePreviewPage page)
    {
        if(PreviewPages.SelectedItem!=page)return;
        StaticPreview.Source=page.Image;
        PreviewPlaceholder.Visibility=page.Image==null?Visibility.Visible:Visibility.Collapsed;
        PreviewPlaceholderIcon.Visibility=page.Image==null?Visibility.Visible:Visibility.Collapsed;
        PreviewPlaceholder.Text=page.Attempted?"此页未能生成静态画面":"正在生成所选页…";
        StaticNotes.Text=page.Attempted?(string.IsNullOrWhiteSpace(page.Notes)?"（本页无备注或无法读取）":page.Notes):"";
        PreviewStatus.Text=$"第 {page.Number} / {previewPages.Length} 页 · "+(page.Image!=null?"静态预览（可选择其他页）":page.Attempted?"此页预览失败，可重试或直接放映":"正在生成…");
    }
    private async Task RunPreviewAsync(PresentationFileView file,CancellationTokenSource cancellation)
    {
        var token=cancellation.Token;
        PresentationEngine? active=null;
        bool idleExpired=false;
        bool Current()=>!previewStopRequested && !token.IsCancellationRequested && !closing && previewId==file.Id && ReferenceEquals(previewCancellation,cancellation);
        try
        {
            previewAwaitingEngine=true;
            var opened=await OpenDocumentAsync(file,IntPtr.Zero,1,1,1,token);
            previewAwaitingEngine=false;
            active=opened.Engine;
            if(!Current())return;
            int count=opened.State.GetProperty("count").GetInt32();
            if(count is <1 or >100000)throw new InvalidOperationException("Invalid page count");
            previewPages=Enumerable.Range(1,count).Select(i=>new InlinePreviewPage(i)).ToArray();
            PreviewPages.ItemsSource=previewPages;
            PreviewPages.SelectedIndex=0;
            previewBudget=8;UpdateButtons();
            while(Current())
            {
                // The selected page always takes precedence over background thumbnails.
                var selected=PreviewPages.SelectedItem as InlinePreviewPage;
                var page=selected is {Attempted:false}?selected:null;
                if(page==null && previewBudget>0)
                {
                    page=previewPages.FirstOrDefault(p=>!p.Attempted);
                    if(page!=null)previewBudget--;
                }
                if(page==null)
                {
                    UpdateButtons();
                    if(!await previewSignal.WaitAsync(TimeSpan.FromMinutes(3),token))
                    {
                        idleExpired=true;
                        if(Current())PreviewStatus.Text="预览引擎已空闲释放。已有画面仍可查看，点击加载可继续生成。";
                        break;
                    }
                    continue;
                }
                var cached=await GetPreviewAsync(active,file,page.Number,token);
                token.ThrowIfCancellationRequested();
                if(!Current())return;
                page.Image=cached.Image;
                page.Notes=cached.Notes;
                page.Attempted=true;
                if(page.Image!=null)
                {
                    previewCache.Enqueue(page);
                    // Bound decoded images for large presentations; a discarded
                    // page is generated on demand from the engine's scratch PNG.
                    while(previewCache.Count>64)
                    {
                        var oldest=previewCache.Dequeue();
                        if(oldest==PreviewPages.SelectedItem){previewCache.Enqueue(oldest);continue;}
                        oldest.Image=null;oldest.Notes="";oldest.Evicted=true;
                    }
                }
                ShowStaticPage(page);
                UpdateButtons();
            }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch(Exception)
        {
            if(Current())
            {
                PreviewStatus.Text="静态预览未能完成。请点击加载静态预览重试，或直接放映。";
                if(StaticPreview.Source==null){PreviewPlaceholder.Text="预览失败";PreviewPlaceholder.Visibility=Visibility.Visible;PreviewPlaceholderIcon.Visibility=Visibility.Visible;}
            }
        }
        finally
        {
            if(active!=null)await ReleaseDocumentAsync(active,!idleExpired);
            if(ReferenceEquals(previewCancellation,cancellation))
            {
                previewCancellation=null;previewAwaitingEngine=false;
                if(!closing)UpdateButtons();
            }
            cancellation.Dispose();
        }
    }
}
