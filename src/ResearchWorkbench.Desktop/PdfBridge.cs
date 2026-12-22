using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace ResearchWorkbench.Desktop;

internal sealed class PdfBridge(WebView2 view, string profile)
{
    private const string Origin="https://reader.invalid/index.html";
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource<PdfCheck>? result;
    private readonly SemaphoreSlim gate = new(1);
    private string session="";
    private PdfData? pdf;
    private int next;
    public event Action<string,PageGeometry?>? Selected;
    public event Action<string>? Link;
    public event Action<string,string>? SelectionAction;
    public event Action<string,string,PageGeometry>? Annotate;
    public event Action<int>? FindPage;
    public event Action? CloseRequested;
    public event Action? TooLarge;
    private PdfBox? bounds;
    public bool Continuous {get;set;}
    public event Action? VisiblePageChanged;
    public event Action<string>? ToolChanged;
    public event Action<PageGeometry,string,string,Annotation?,Action<bool>>? BookmarkRequested;
    public event Action<Annotation[]>? EraseRequested;
    private Dictionary<string,Annotation> painted=[];
    public void Tool(string value)=>Send(new {v=1,kind="tool",session,id=active,value});
    public void Paint(Annotation[] marks,string? focus=null)
    {
        if(active=="")return;
        painted=marks.Where(m=>m.AttachmentId==active && (Continuous || m.PageNo==Position.Page)).ToDictionary(m=>m.Id);
        var list=painted.Values.Select(m=>
        {
            var geometry=JsonSerializer.Deserialize<PageGeometry>(m.Geometry)!;
            return new {id=m.Id,page=m.PageNo,kind=m.Kind,color=m.Color,boxes=geometry.Boxes,ink=geometry.Ink,
                bookmark=geometry.Bookmark,content=geometry.Bookmark?m.Comment:null,quote=geometry.Bookmark?m.Quote:null,revision=m.Revision};
        });
        Send(new {v=1,kind="marks",session,id=active,page=Position.Page,list,focus});
    }
    public Position Position { get; private set; } = new();
    public int Pages { get; private set; }
    public bool HasText { get; private set; }

    public async Task StartAsync(bool offline)
    {
        var web=await BrowserGuard.StartAsync(view,profile,true,_=>Fail());
        if (offline)
        {
            await web.CallDevToolsProtocolMethodAsync("Network.enable","{}");
            await web.CallDevToolsProtocolMethodAsync("Network.emulateNetworkConditions",
                """{"offline":true,"latency":0,"downloadThroughput":0,"uploadThroughput":0}""");
        }
        web.SetVirtualHostNameToFolderMapping("reader.invalid",Path.Combine(AppContext.BaseDirectory,"Reader"),
            CoreWebView2HostResourceAccessKind.Deny);
        web.NavigationStarting+=(_,e)=>e.Cancel=e.Uri!=Origin;
        web.WebResourceRequested+=(_,e)=>
        {
            if (!e.Request.Uri.StartsWith("https://reader.invalid/",StringComparison.Ordinal) || e.Request.Method!="GET")
                e.Response=BrowserGuard.Block(web);
        };
        web.WebMessageReceived+=Receive;
        web.Navigate(Origin);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    public Task<PdfCheck> InspectAsync(PdfData data,CancellationToken token) =>
        view.Dispatcher.InvokeAsync(()=>OpenAsync(data,new(),token)).Task.Unwrap();
    public async Task<PdfCheck> OpenAsync(PdfData data,Position position,CancellationToken token=default,
        Action<byte[]>? captureFirstPage=null)
    {
        await gate.WaitAsync(token);
        try
        {
            await ready.Task.WaitAsync(token);
            result=new(TaskCreationOptions.RunContinuationsAsynchronously);
            active="";
            painted.Clear();
            session=Keys.New();
            pdf=data;
            next=0;
            Position=position;
            Send(new {v=1,kind="begin",session,id=data.AttachmentId,length=data.Bytes.Length,page=position.Page,
                scale=position.Scale,x=position.X,y=position.Y,rotation=position.Rotation,continuous=Continuous});
            var parsed=await result.Task.WaitAsync(TimeSpan.FromSeconds(30),token);
            if(captureFirstPage!=null)
            {
                // Keep the same render lock until the isolated validator yields this job's first page.
                if(position.Page!=1 || view.CoreWebView2.Source!=Origin || active!=data.AttachmentId)
                    throw new WorkbenchException(Failure.IntegrityFailed);
                var json=await view.CoreWebView2.ExecuteScriptAsync("""
                    (()=>{
                        const src=document.querySelector("canvas"), dst=document.createElement("canvas");
                        const scale=Math.min(1,800/src.width,1050/src.height);
                        dst.width=Math.max(1,Math.round(src.width*scale));
                        dst.height=Math.max(1,Math.round(src.height*scale));
                        dst.getContext("2d").drawImage(src,0,0,dst.width,dst.height);
                        return dst.toDataURL("image/png").split(",")[1];
                    })()
                    """).WaitAsync(TimeSpan.FromSeconds(8),token);
                if(JsonSerializer.Deserialize<string>(json) is not {Length:>0 and <5000000} png)
                    throw new WorkbenchException(Failure.InvalidPdf);
                captureFirstPage(Convert.FromBase64String(png));
            }
            return parsed;
        }
        finally { pdf=null;gate.Release(); }
    }
    public string Active=>active;
    public async Task CloseAsync()
    {
        await gate.WaitAsync();
        try
        {
            if(active=="")return;
            result=new(TaskCreationOptions.RunContinuationsAsynchronously);
            Send(new {v=1,kind="close",session,id=active});
            await result.Task.WaitAsync(TimeSpan.FromSeconds(15));
            active="";
            painted.Clear();
            session="";
            Pages=0;
            HasText=false;
            Position=new();
        }
        finally {gate.Release();}
    }
    public async Task MoveAsync(Position position)
    {
        await gate.WaitAsync();
        var previous=Position;
        try
        {
            if(active=="" || position.Page<1 || position.Page>Pages)throw new WorkbenchException(Failure.InvalidInput);
            result=new(TaskCreationOptions.RunContinuationsAsynchronously);
            Position=position;
            Send(new {v=1,kind="page",session,id=active,page=position.Page,scale=position.Scale,x=position.X,y=position.Y,rotation=position.Rotation,continuous=Continuous});
            await result.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch{Position=previous;active="";throw;}
        finally{gate.Release();}
    }
    private void Send(object value)=>view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(value));
    private void Fail(bool locked=false)=>result?.TrySetException(new WorkbenchException(locked?Failure.LockedPdf:Failure.InvalidPdf));
    private string active="";
    private void Receive(object? sender,CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (sender!=view.CoreWebView2 || e.Source!=Origin || e.WebMessageAsJson.Length>32768) return;
        try
        {
            using var doc=JsonDocument.Parse(e.WebMessageAsJson);
            var m=doc.RootElement;
            string? Text(string field)=>m.GetProperty(field).GetString();
            if (m.GetProperty("v").GetInt32()!=1) return;
            string? kind=Text("kind");
            if (kind=="ready") {ready.TrySetResult();return;}
            if (session=="" || Text("session")!=session || Text("id")!=(pdf?.AttachmentId??active)) return;
            if (kind=="closed") {result?.TrySetResult(new(0,""));return;}
            if (kind=="read" && pdf!=null && m.GetProperty("offset").GetInt32()==next && next<pdf.Bytes.Length)
            {
                int count=Math.Min(196608,pdf.Bytes.Length-next);
                Send(new {v=1,kind="chunk",session,id=pdf.AttachmentId,offset=next,chunk=Convert.ToBase64String(pdf.Bytes,next,count)});
                next+=count;
            }
            if (kind=="error") Fail(m.GetProperty("locked").GetBoolean());
            if(kind=="toolState" && Text("value") is "" or "pen" or "area" or "eraser" or "bookmark")
                ToolChanged?.Invoke(Text("value")!);
            if(kind is "bookmark" or "erase" && active!="" && pdf==null && gate.CurrentCount!=0 &&
                m.GetProperty("page").GetInt32()==Position.Page)
            {
                Annotation? Match(JsonElement item)
                {
                    string? key=item.GetProperty("mark").GetString();
                    return key!=null && painted.TryGetValue(key,out var entry) && entry.AttachmentId==active &&
                        entry.PageNo==Position.Page && entry.Revision==item.GetProperty("revision").GetInt32()?entry:null;
                }
                if(kind=="erase")
                {
                    var targets=m.GetProperty("targets");
                    if(targets.GetArrayLength() is <1 or >256)return;
                    var hits=new List<Annotation>();
                    foreach(var target in targets.EnumerateArray())
                    {
                        if(Match(target) is not {IsInk:true} stroke)return;
                        hits.Add(stroke);
                    }
                    EraseRequested?.Invoke(hits.ToArray());
                }
                else
                {
                    string source=session;
                    int request=m.GetProperty("request").GetInt32();
                    void Reply(bool ok)
                    {
                        if(session==source && active!="")Send(new {v=1,kind="bookmarkResult",session,id=active,request,ok});
                    }
                    var existing=Text("mark")==""?null:Match(m);
                    if((Text("mark")=="" || existing is {IsBookmark:true}) &&
                        Text("comment") is {Length:>0 and <=4000} content && !string.IsNullOrWhiteSpace(content) &&
                        Text("quote") is {Length:<=2048} excerpt &&
                        m.GetProperty("geometry").Deserialize<PageGeometry>() is {Valid:true,Bookmark:true} anchor &&
                        anchor.Bounds==bounds)
                        BookmarkRequested?.Invoke(anchor,excerpt,content,existing,Reply);
                    else Reply(false);
                }
                return;
            }
            if(kind=="viewport" && Continuous && active!="" && pdf==null && gate.CurrentCount!=0)
            {
                int visible=m.GetProperty("page").GetInt32();
                double left=m.GetProperty("x").GetDouble(),top=m.GetProperty("y").GetDouble();
                if(visible<1 || visible>Pages || left is not (>=0 and <=1) || top is not (>=0 and <=1) ||
                    m.GetProperty("bounds").Deserialize<PdfBox>() is not {Valid:true} box)return;
                Position=Position with {Page=visible,X=left,Y=top};
                bounds=box;
                HasText=m.GetProperty("hasText").GetBoolean();
                VisiblePageChanged?.Invoke();
            }
            if(kind=="scroll" && (gate.CurrentCount==0 || m.GetProperty("page").GetInt32()!=Position.Page))return;
            if (kind is "scroll" or "rendered" or "selection")
            {
                double x=m.GetProperty("x").GetDouble(), y=m.GetProperty("y").GetDouble();
                if (x is not (>=0 and <=1) || y is not (>=0 and <=1)) return;
                Position=Position with { X=x,Y=y };
            }
            if (kind=="rendered" && (pdf!=null || active!=""))
            {
                Pages=m.GetProperty("pages").GetInt32();
                if (Pages<Position.Page || Pages>100000 || (pdf!=null && next!=pdf.Bytes.Length)) { Fail(); return; }
                HasText=m.GetProperty("hasText").GetBoolean();
                bounds=m.GetProperty("bounds").Deserialize<PdfBox>();
                if(pdf!=null)active=pdf.AttachmentId;
                result?.TrySetResult(new(Pages,Text("title")??""));
            }
            if(kind=="selection" && Text("text") is { Length: >0 and <=1024 } text &&
                m.GetProperty("page").GetInt32()==Position.Page)
            {
                var geometry=m.GetProperty("geometry").Deserialize<PageGeometry>();
                Selected?.Invoke(text,geometry is {Valid:true} && geometry.Bounds==bounds?geometry:null);
            }
            if(kind=="closeTab" && active!="" && pdf==null)CloseRequested?.Invoke();
            if(kind=="tooLarge")TooLarge?.Invoke();
            if(kind=="findPage" && m.GetProperty("page").GetInt32() is int page && page>0 && page<=Pages)FindPage?.Invoke(page);
            if(kind=="annotate" && active!="" && m.GetProperty("page").GetInt32()==Position.Page &&
                Text("action") is string action && action is "mark" or "comment" or "note" or "area" or "ink" &&
                Text("text") is {Length:<=2048} quote && (action is "area" or "ink" || quote.Length>0) &&
                m.GetProperty("geometry").Deserialize<PageGeometry>() is {Valid:true,Bookmark:false} shape && shape.Bounds==bounds && (action=="ink")== (shape.Ink!=null))
                Annotate?.Invoke(action,quote,shape);
            if (kind is "note" or "copy" && Text("text") is { Length: >0 and <=1024 } snippet)
                SelectionAction?.Invoke(kind,snippet);
            if (kind=="link" && Text("text") is { Length: >0 and <=2048 } url) Link?.Invoke(url);
        }
        catch(Exception ex) when(ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { Fail(); }
    }
}
