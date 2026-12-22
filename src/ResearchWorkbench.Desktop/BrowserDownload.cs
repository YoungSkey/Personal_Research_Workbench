using Microsoft.Web.WebView2.Core;
using ResearchWorkbench.Infrastructure;

namespace ResearchWorkbench.Desktop;

internal sealed partial class SiteBrowser
{
    public Func<string,DeliverFile,Task>? OfferPaperAsync {get;set;}
    private bool handlingPaper;
    private string? previewStage,previewAddress;
    private bool saveApproved;

    private void ConfigurePdfSaving(CoreWebView2 web)
    {
        web.SaveAsUIShowing+=(_,e)=>
        {
            // Save As must never choose a browser-provided destination or silently save HTML.
            if(stopped || previewStage==null || previewAddress!=Address || saveApproved ||
                !policy.CanOfferPaper(site,Address,e.ContentMimeType,"",null))
            {e.Cancel=true;return;}
            e.SuppressDefaultDialog=true;
            e.AllowReplace=false;
            e.SaveAsFilePath=previewStage;
            saveApproved=true;
        };
    }

    public async Task SaveCurrentPdfAsync()
    {
        if(stopped || IsDownloading || OfferPaperAsync==null || !policy.CanBrowse(site) ||
            Result!="已打开" || BrowserNavigation.ParseAddress(Address)==null)return;
        string address=Address;
        handlingPaper=true;
        try
        {
            await OfferPaperAsync(new Uri(address).IdnHost,(stage,token)=>View.Dispatcher.InvokeAsync(async ()=>
            {
                if(stopped || Address!=address || !policy.CanBrowse(site))
                    throw new WorkbenchException(Failure.TargetChanged);
                previewStage=stage;
                previewAddress=address;
                saveApproved=false;
                download=new(TaskCreationOptions.RunContinuationsAsynchronously);
                try
                {
                    await Web.ShowSaveAsUIAsync().WaitAsync(TimeSpan.FromSeconds(30),token);
                    if(!saveApproved && operation==null)throw new WorkbenchException(Failure.InvalidPdf);
                    await download.Task.WaitAsync(TimeSpan.FromSeconds(90),token);
                }
                finally
                {
                    if(operation?.State==CoreWebView2DownloadState.InProgress)operation.Cancel();
                    previewStage=previewAddress=null;
                    saveApproved=false;
                    download=null;
                    operation=null;
                }
            }).Task.Unwrap());
        }
        finally {handlingPaper=false;}
    }

    private void HandleNativeDownload(CoreWebView2DownloadStartingEventArgs e)
    {
        var op=e.DownloadOperation;
        if(stopped || operation!=null || OfferPaperAsync==null ||
            !policy.CanOfferPaper(site,op.Uri,op.MimeType,e.ResultFilePath,op.TotalBytesToReceive))
        {
            e.Cancel=true;
            Notice?.Invoke("仅接收浏览器中的单篇 PDF，文件上限 128 MiB。");
            audit.Record(EventName.Blocked,Failure.PolicyDenied,site);
            return;
        }
        if(previewStage!=null && previewAddress==Address && op.Uri==previewAddress && download!=null)
        {
            e.ResultFilePath=previewStage;
            ObserveDownload(op,download);
            return;
        }
        if(handlingPaper){e.Cancel=true;Notice?.Invoke("请先完成当前文件的核对。");return;}
        var deferral=e.GetDeferral();
        string host=new Uri(op.Uri).IdnHost;
        bool released=false;
        handlingPaper=true;
        // Leave the WebView callback before showing modal WPF controls.
        _=View.Dispatcher.InvokeAsync(async ()=>
        {
            try
            {
                if(stopped || OfferPaperAsync==null)return;
                await OfferPaperAsync(host,(path,token)=>View.Dispatcher.InvokeAsync(async ()=>
                {
                    token.ThrowIfCancellationRequested();
                    if(stopped || !policy.CanBrowse(site))throw new WorkbenchException(Failure.PolicyDenied);
                    var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    e.ResultFilePath=path;
                    ObserveDownload(op,completion);
                    released=true;
                    deferral.Complete();
                    try {await completion.Task.WaitAsync(TimeSpan.FromSeconds(120),token);}
                    finally
                    {
                        if(op.State==CoreWebView2DownloadState.InProgress)op.Cancel();
                        operation=null;
                    }
                }).Task.Unwrap());
            }
            catch(Exception ex)
            {
                var code=ex is WorkbenchException error?error.Code:Failure.WriteFailed;
                audit.Record(EventName.Error,code,site);
                Notice?.Invoke(WorkspaceModel.Explain(code));
            }
            finally
            {
                if(!released){e.Cancel=true;deferral.Complete();}
                handlingPaper=false;
            }
        });
    }

    private void ObserveDownload(CoreWebView2DownloadOperation op,TaskCompletionSource completion)
    {
        DownloadEvents++;
        operation=op;
        op.BytesReceivedChanged+=(_,_)=>{if(op.BytesReceived>FileLimits.Bytes)op.Cancel();};
        op.StateChanged+=(_,_)=>
        {
            if(op.State==CoreWebView2DownloadState.Completed)completion.TrySetResult();
            if(op.State==CoreWebView2DownloadState.Interrupted)
                completion.TrySetException(new WorkbenchException(op.BytesReceived>FileLimits.Bytes?Failure.TooLarge:Failure.Interrupted));
        };
    }
}
