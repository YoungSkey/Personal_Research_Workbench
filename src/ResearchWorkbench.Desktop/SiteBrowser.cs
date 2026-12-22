using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace ResearchWorkbench.Desktop;

/// <summary>Each shortcut owns an isolated, user-operated browser. The offline fixture never browses the web.</summary>
internal sealed partial class SiteBrowser(Site site, string profile, AccessPolicy policy, IAudit audit, byte[]? sample)
{
    public WebView2 View { get; } = new();
    public event Action<string>? Notice;
    public event Action<string>? Selected;
    public event Action<string>? HostChanged;
    public string Host { get; private set; } = "";
    public bool IsDownloading => download!=null || handlingPaper;
    public int DownloadEvents { get; private set; }
    public int Denials { get; private set; }
    public int ResponsesOutsidePolicy { get; private set; }
    public string Result { get; private set; } = "未测";
    private CoreWebView2 Web => View.CoreWebView2;
    private TaskCompletionSource? download;
    private CoreWebView2DownloadOperation? operation;
    private string? destination;
    private bool stopped;
    private ulong? activeNavigation;
    public string Address { get; private set; } = "";
    public Site Source => site==Site.Fixture ? site : BrowserNavigation.Source(Host);
    public event Action<string>? AddressChanged;
    private const string DownloadUrl="https://sample.invalid/download";
    private const string PreviewUrl="https://sample.invalid/preview";

    private Verdict Decide(string url, string type="Document", string method="GET")
    {
        Purpose use = site!=Site.Fixture ? Purpose.Browse : type!="Document" ? Purpose.Resource : url switch
        {
            DownloadUrl when download!=null => Purpose.Download,
            PreviewUrl => Purpose.Preview,
            _ => Purpose.Page
        };
        return policy.Decide(new(site,use,url,type,"Side",Method:method));
    }

    private void Deny(string url)
    {
        Denials++;
        var verdict=policy.Decide(new(site,Purpose.Popup,url,"Document","Side"));
        Result="已阻止";
        Notice?.Invoke(site==Site.Fixture ? $"已阻止 {verdict.Host} · 受控样例无法联网。" :
            "已阻止外部应用、非网页地址或未获准的操作。可继续浏览当前网页。");
        HostChanged?.Invoke(Host);
        audit.Record(EventName.Blocked,Failure.PolicyDenied,site);
    }

    private void UpdateSource()
    {
        if(stopped) return;
        var decision=Decide(Web.Source);
        if(!decision.Allowed) return;
        Host=decision.Host;
        Address=Web.Source;
        AddressChanged?.Invoke(Address);
        HostChanged?.Invoke(Host);
    }

    public async Task InitializeAsync()
    {
        bool browsing=policy.CanBrowse(site);
        var web=await BrowserGuard.StartAsync(View,profile,false,Deny,browsing);
        if(browsing)
        {
            ConfigurePdfSaving(web);
            web.NewWindowRequested+=(_,e)=>
            {
                e.Handled=true;
                string url=e.Uri;
                if(!e.IsUserInitiated || !Decide(url).Allowed) { Deny(url);return; }
                // Do not let a target="_blank" link start the system browser.
                View.Dispatcher.BeginInvoke(()=>
                {
                    if(!stopped && Decide(url).Allowed) web.Navigate(url);
                });
            };
        }
        web.NavigationStarting+=(_,e)=>
        {
            var decision=Decide(e.Uri);
            if(stopped || !decision.Allowed)
            {
                e.Cancel=true;
                Deny(e.Uri);
                return;
            }
            activeNavigation=e.NavigationId;
            Result="正在加载";
            HostChanged?.Invoke(Host);
        };
        web.SourceChanged+=(_,_)=>UpdateSource();
        web.NavigationCompleted+=(_,e)=>
        {
            if(stopped || activeNavigation!=e.NavigationId || e.WebErrorStatus==CoreWebView2WebErrorStatus.OperationCanceled) return;
            Result=e.HttpStatusCode switch
            {
                401=>"需原站登录",
                403=>"原站拒绝访问 (403)",
                429=>"原站限制访问 (429)",
                >=400=>"原站返回错误 "+e.HttpStatusCode,
                _ when !e.IsSuccess=>"连接失败 · "+e.WebErrorStatus,
                _=>"已打开"
            };
            UpdateSource();
            if(Web.Source==PreviewUrl && site==Site.Fixture) Notice?.Invoke("在线预览，尚未保存。可使用样例下载或选择本地 PDF。");
            else if(e.HttpStatusCode==429) Notice?.Invoke("原站限制访问 (429)。如有验证，请在网页内手动完成。若无验证入口，请稍后再试。");
            else if(Result!="已打开") Notice?.Invoke(Result+"。本地结果已保留。");
            else if(browsing && policy.CanReceiveArxiv(Address)) Notice?.Invoke("网页预览尚未归档。点下方保存按钮，核对地址与论文后接收。");
            else if(browsing) Notice?.Invoke("网页内点下载，或在 PDF 预览页点「下载当前 PDF」。选中题名后右键可收录。");
        };
        if(site==Site.Fixture) ServeFixture(web);
        web.ContextMenuRequested+=(_,e)=>
        {
            if(browsing && e.ContextMenuTarget.IsEditable)
            {
                for(int i=e.MenuItems.Count-1;i>=0;i--)
                    if(e.MenuItems[i].Name is not ("copy" or "cut" or "paste" or "selectAll" or "undo" or "redo"))
                        e.MenuItems.RemoveAt(i);
                return;
            }
            e.Handled=true;
            if(e.ContextMenuTarget.HasSelection && e.ContextMenuTarget.SelectionText is {Length:>0 and <=1024} title)
                Selected?.Invoke(title.Trim());
            else Notice?.Invoke("请先选中题名，再右键收录。");
        };
        web.DownloadStarting+=(_,e)=>
        {
            e.Handled=true;
            var op=e.DownloadOperation;
            if(browsing){HandleNativeDownload(e);return;}
            if(stopped || destination==null || download==null || operation!=null || op.Uri!=DownloadUrl ||
                !policy.Decide(new(site,Purpose.Download,op.Uri,"Document","Side")).Allowed)
            {
                e.Cancel=true;
                Notice?.Invoke(browsing && policy.CanReceiveArxiv(Address)
                    ?"请点工作台下方的「保存这篇 arXiv 公开 PDF…」，核对目标后接收。"
                    :"此网页下载不能直接归档。可先收录题名，再补充本地 PDF。");
                audit.Record(EventName.Blocked,Failure.PolicyDenied,site);
                return;
            }
            DownloadEvents++;
            e.ResultFilePath=destination;
            operation=op;
            op.BytesReceivedChanged+=(_,_)=>{ if(op.BytesReceived>128*1024*1024)op.Cancel(); };
            op.StateChanged+=(_,_)=>
            {
                if(op.State==CoreWebView2DownloadState.Completed) download?.TrySetResult();
                if(op.State==CoreWebView2DownloadState.Interrupted) download?.TrySetException(new WorkbenchException(Failure.Interrupted));
            };
        };
    }

    private void ServeFixture(CoreWebView2 web)
    {
        web.WebResourceRequested+=(_,e)=>
        {
            string url=e.Request.Uri;
            string type=e.ResourceContext.ToString();
            var verdict=Decide(url,type,e.Request.Method);
            if(stopped || e.RequestedSourceKind!=CoreWebView2WebResourceRequestSourceKinds.Document || !verdict.Allowed)
            {
                e.Response=BrowserGuard.Block(web);
                Denials++;
                audit.Record(EventName.Blocked,Failure.PolicyDenied,site);
                return;
            }
            if(sample==null) {e.Response=BrowserGuard.Block(web);return;}
            bool pdf=url is PreviewUrl or DownloadUrl;
            var bytes=pdf?sample:System.Text.Encoding.UTF8.GetBytes(SamplePage);
            string mime=pdf?"application/pdf":"text/html; charset=utf-8";
            string headers=$"Content-Type: {mime}\r\nCache-Control: no-store\r\nContent-Length: {bytes.Length}\r\n";
            if(url==DownloadUrl) headers+="Content-Disposition: attachment; filename=paper.pdf\r\n";
            e.Response=web.Environment.CreateWebResourceResponse(new MemoryStream(bytes,false),200,"OK",headers);
        };
        web.WebResourceResponseReceived+=(_,e)=>
        {
            if(site==Site.Fixture && !e.Request.Uri.StartsWith("https://sample.invalid/",StringComparison.Ordinal) && e.Response.StatusCode!=403)
                ResponsesOutsidePolicy++;
        };
    }

    public void Navigate(Uri address)
    {
        if(stopped || !policy.CanBrowse(site) || !Decide(address.AbsoluteUri).Allowed)
            throw new WorkbenchException(Failure.PolicyDenied);
        Web.Navigate(address.AbsoluteUri);
    }

    public Task ReceiveAsync(string path,CancellationToken token) => View.Dispatcher.InvokeAsync(async () =>
    {
        if(stopped || site!=Site.Fixture || download!=null || !policy.Enabled(site)) throw new WorkbenchException(Failure.PolicyDenied);
        destination=path;
        download=new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Web.Navigate(DownloadUrl);
            await download.Task.WaitAsync(TimeSpan.FromSeconds(30),token);
        }
        finally
        {
            if(operation?.State==CoreWebView2DownloadState.InProgress) operation.Cancel();
            operation=null;
            destination=null;
            download=null;
        }
    }).Task.Unwrap();

    public void OpenHome() => Web.Navigate(policy.HomePage(site).AbsoluteUri);
    public void Back() { if(Web.CanGoBack) Web.GoBack(); }
    public void Forward() { if(Web.CanGoForward) Web.GoForward(); }
    public void Refresh() { if(Decide(Web.Source).Allowed) Web.Reload(); }
    public void Preview() { if(site==Site.Fixture) Web.Navigate(PreviewUrl); }
    public async Task StopAsync(bool clear)
    {
        stopped=true;
        operation?.Cancel();
        download?.TrySetException(new WorkbenchException(Failure.PolicyDenied));
        Web.Stop();
        if(clear)
        {
            await Web.Profile.ClearBrowsingDataAsync();
            if(site==Site.Fixture && (await Web.CookieManager.GetCookiesAsync("https://sample.invalid/")).Count!=0)
                throw new WorkbenchException(Failure.IntegrityFailed);
        }
        View.Dispose();
    }

    private const string SamplePage="""
        <!doctype html><html lang="zh-CN"><meta charset="utf-8">
        <style>body{font:15px/1.7 "Microsoft YaHei UI";padding:16px;color:#173248}h2{line-height:1.35;color:#155ba4}
        small{color:#547084}a{color:#155ba4;margin-right:12px}hr{border:0;border-top:1px solid #d8e6ef}</style>
        <small>本地受控样例 · 无外部请求</small><h2>Measuring Drift in Diffusion Models</h2>
        Li, Ming &nbsp; · &nbsp; 陈雪 &nbsp; · &nbsp; 2024
        <p>选中上方题名并右键核对，或用“收录题名”确认检索词。先保存题录，再接收全文。</p><hr>
        <form method="get" action="/"><button name="view" value="sample">查看样例</button></form>
        <p><a href="/preview">在线预览</a><a href="https://outside.invalid/paper">未准入外链</a>
        <a href="https://outside.invalid/window" target="_blank">新窗口</a></p>
        </html>
        """;
}
