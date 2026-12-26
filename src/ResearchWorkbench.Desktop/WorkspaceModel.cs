using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ResearchWorkbench.Desktop;

internal sealed partial class WorkspaceModel(IWorkspace library) : ObservableObject
{
    private int request;
    private CancellationTokenSource? search;
    [ObservableProperty] private string query="";
    [ObservableProperty] private string message="本地就绪。选中参考文献后，先查本地。";
    [ObservableProperty] private string resultLabel="本地文献";
    [ObservableProperty] private string returnLabel="返回论文";
    [ObservableProperty] private string originLabel="未分类文献";
    [ObservableProperty] private string pageLabel="未打开";
    [ObservableProperty] private string documentTitle="文献库";
    [ObservableProperty] private PaperView[] papers=[];
    [ObservableProperty] private PaperView[] recent=[];
    [ObservableProperty] private PaperView? selected;
    [ObservableProperty] private ProjectRef[] projects=[];
    [ObservableProperty] private ProjectRef? scope;
    [ObservableProperty] private string title="";
    [ObservableProperty] private string authors="";
    [ObservableProperty] private string venue="";
    [ObservableProperty] private string volume="";
    [ObservableProperty] private string issue="";
    [ObservableProperty] private string pages="";
    [ObservableProperty] private string abstractText="";
    [ObservableProperty] private string year="";
    [ObservableProperty] private string doi="";
    [ObservableProperty] private string note="";
    [ObservableProperty] private string citationTags="";
    [ObservableProperty] private string sourceName="手填";
    [ObservableProperty] private string host="未连接";
    [ObservableProperty] private string targetLabel="先收录或选择本地条目";
    [ObservableProperty] private string[] jobs=[];
    [ObservableProperty] private string jobLabel="任务";
    public Lookup? Origin { get; private set; }
    public PaperView? Current { get; set; }
    public Transfer[] Transfers { get; private set; }=[];
    private Site source;
    public Site EditSource=>source;
    public string? ProjectId => Origin!=null ? Origin.ProjectId : Scope?.Id;
    public string ProjectName(string? id) => Projects.FirstOrDefault(p=>p.Id==id)?.Path ?? "未分类文献";
    public static string Label(Site site) => site switch
    {
        Site.Cnki=>"中国知网",Site.Scholar=>"Google Scholar",Site.Fixture=>"受控样例",Site.Web=>"网页",Site.OpenPdf=>"arXiv 公开 PDF",_=>"本地"
    };
    partial void OnScopeChanged(ProjectRef? value) => OriginLabel=ProjectName(ProjectId);
    partial void OnSelectedChanged(PaperView? value) => TargetLabel=value==null ? "先收录或选择本地条目" : "当前条目  "+value.Title;
    public void Capture(Position pos,bool fromLibrary=false)
    {
        Origin??=new(Keys.New(),Scope?.Id,fromLibrary?null:Current,pos);
        OriginLabel=ProjectName(ProjectId);
        if (Origin.Original!=null) ReturnLabel=$"返回{(Origin.Original.Title=="Reading Diffusion Trajectories"?" A":"原文")} 第 {Origin.Position.Page} 页";
    }
    public void Reset()
    {
        Origin=null;
        ReturnLabel="返回论文";
        OriginLabel=ProjectName(ProjectId);
    }

    [RelayCommand(AllowConcurrentExecutions=true)]
    public async Task FindAsync()
    {
        int seq=++request;
        search?.Cancel();
        using var cts=new CancellationTokenSource();
        search=cts;
        try
        {
            if (!string.IsNullOrWhiteSpace(Query) && !Terms.CanSearch(Query))
            {
                Message="只选中了引用编号，请补充题名或 DOI。";
                Papers=[];
                Selected=null;
                return;
            }
            var matches=await library.SearchAsync(Query,Query==""?Scope?.Id:null,cts.Token);
            if (seq!=request) return;
            Papers=matches;
            Selected=matches.FirstOrDefault();
            ResultLabel=matches.Length==0?"本地未找到 · 可收录题名":$"本地匹配  {matches.Length} 项";
        }
        catch (OperationCanceledException) when(cts.IsCancellationRequested) { /* superseded */ }
        finally { if(seq==request) search=null; }
    }

    public string[] CitationProjectIds {get;private set;}=[];
    public string? CitationProjectId=>CitationProjectIds.FirstOrDefault();
    public void SetCitationProjects(string[] projects)
    {
        CitationProjectIds=projects.Distinct(StringComparer.Ordinal).ToArray();
        OnPropertyChanged(nameof(CitationProjectIds));
    }
    private static readonly System.Text.RegularExpressions.Regex TagPattern=new(@"(?<!\S)#([\p{L}\p{N}_-]{1,32})(?![\p{L}\p{N}_-])");
    private string initialTags="";
    public void Edit(Citation c,string? project,string[]? projects=null)
    {
        SetCitationProjects(projects??(project==null?[]:[project]));
        initialTags=CitationTags=string.Join("；",TagPattern.Matches(c.Note).Select(m=>m.Groups[1].Value).Distinct());
        Title=c.Title.Trim('"','“','”');
        Authors=c.Authors;
        Venue=c.Venue;Volume=c.Volume;Issue=c.Issue;Pages=c.Pages;AbstractText=c.Abstract;
        Year=c.Year?.ToString()??"";
        Doi=c.Doi;
        Note=c.Note;
        source=c.Source;
        SourceName=Label(source);
    }
    public Citation CitationSnapshot()
    {
        if (Year!="" && !int.TryParse(Year,out _)) throw new WorkbenchException(Failure.InvalidInput);
        string body=Note;
        if(CitationTags!=initialTags)
        {
            var labels=CitationTags.Split([';','；',',','，',' ','\t','\r','\n'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
                .Select(t=>t.TrimStart('#')).Distinct(StringComparer.Ordinal).ToArray();
            if(labels.Any(t=>!System.Text.RegularExpressions.Regex.IsMatch(t,@"\A[\p{L}\p{N}_-]{1,32}\z")))
                throw new WorkbenchException(Failure.InvalidInput);
            var wanted=labels.ToHashSet(StringComparer.Ordinal);
            body=TagPattern.Replace(body,m=>wanted.Contains(m.Groups[1].Value)?m.Value:"");
            var current=TagPattern.Matches(body).Select(m=>m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
            foreach(var label in labels.Where(t=>!current.Contains(t)))
                body+=(body==""?"":"\n")+"#"+label;
        }
        Citation c=new(Title,Authors,Year==""?null:int.Parse(Year),Doi,body,source,Venue,Volume,Issue,Pages,AbstractText);
        if(!Terms.CanSearch(c.Title) || c.Year is <1000 or >9999 || c.Note.Length>64002 ||
            (Terms.Doi(c.Doi) is {Length:>0} doi && !System.Text.RegularExpressions.Regex.IsMatch(doi,@"^10\.[0-9]{4,9}/[^?#\s]+$")))
            throw new WorkbenchException(Failure.InvalidInput);
        return c;
    }
    public async Task<Saved> SaveAsync(PaperView? reuse=null,bool separate=false,Review? edit=null)
    {
        var c=CitationSnapshot();
        if(edit!=null)
        {
            await library.EditAsync(edit,c,CitationProjectIds);
            await RefreshAsync(edit.Id);
            return new(edit.Id);
        }
        var saved=await library.SaveAsync(new(Keys.New(),c,CitationProjectId,reuse?.Id,reuse?.Revision,separate,CitationProjectIds));
        if(saved.PaperId!=null) await RefreshAsync(saved.PaperId);
        return saved;
    }
    public async Task RefreshAsync(string? selectedId=null)
    {
        Recent=await library.SearchAsync("",Scope?.Id);
        await FindAsync();
        if(selectedId!=null)
        {
            var item=Papers.FirstOrDefault(p=>p.Id==selectedId) ?? await library.GetAsync(selectedId);
            if(item!=null && !Papers.Any(p=>p.Id==item.Id))
            {
                ResultLabel=Papers.Length==0?"当前条目 · 未匹配上方检索词":$"当前条目及 {Papers.Length} 项本地匹配";
                Papers=[item,..Papers];
            }
            Selected=item;
        }
        await RefreshJobsAsync();
    }
    public async Task RefreshJobsAsync()
    {
        Transfers=await library.TaskCenterJobsAsync();
        Jobs=Transfers.Select(j=> $"{State(j.State)}  ·  {ProjectName(j.ProjectId)} / {j.Title}\n{Label(j.Source)}  ·  "+
            (j.Error==null ? (j.Reused?"已复用本地文件":$"{j.Bytes:N0} 字节") : Explain(j.Error.Value))).ToArray();
        int running=Transfers.Count(j=>j.State is Stage.Queued or Stage.Receiving or Stage.Validating or Stage.Committing);
        JobLabel=running==0?"任务":$"任务 {running}";
    }
    public static string State(Stage stage)=>stage switch
    {
        Stage.Queued=>"排队",Stage.Receiving=>"接收中",Stage.Validating=>"校验中",Stage.Pending=>"待确认",
        Stage.Committing=>"提交中",Stage.Complete=>"已完成",Stage.Cancelled=>"已取消",_=>"失败"
    };
    public static string Explain(Failure code)=>code switch
    {
        Failure.LibraryBusy=>"有未完成的文件任务，请先在任务中心核对。",
        Failure.RateLimited=>"原站限制了请求，请稍后重试或选择本地 PDF。",
        Failure.AuthRequired or Failure.AccessLimited=>"原站未开放该文件。可在原站核实权限或选择本地 PDF。",
        Failure.Offline=>"未能从原站接收文件，请检查网络和网址，或选择本地 PDF。",
        Failure.LoginPage=>"收到登录网页，未保存正文。请在原站核对权限。",
        Failure.LockedPdf=>"文件受密码保护，请另选已解锁的 PDF。",
        Failure.UnsupportedFormat=>"CAJ 暂不支持，请选择 PDF。",
        Failure.InvalidPdf=>"文件损坏或无法渲染，原有附件未更改。",
        Failure.InvalidInput=>"请核对题名、年份和 DOI，引用编号不能单独收录。",
        Failure.RuntimeMissing=>"请安装或修复 Microsoft Edge WebView2 Evergreen x64 后重启。仍可检索和收录题录。",
        Failure.TargetChanged=>"题名或目标版本不符，请在任务中重新确认。",
        Failure.RevisionConflict=>"条目已更新，请重新查找后确认。",
        Failure.StorageFull=>"空间不足。已保留题录与原件，请释放空间后重试。",
        Failure.FileMissing or Failure.IntegrityFailed=>"文件缺失或校验异常，请重新选择原文件。",
        Failure.Cancelled=>"已取消，原有附件未更改。",
        Failure.PolicyDenied=>"未获准接收。可保存题录并选择已有的本地 PDF。",
        Failure.Interrupted=>"接收中断，请重新选择文件。",
        Failure.TimedOut=>"等待超时，请重试或选择已有的本地文件。",
        Failure.TooLarge=>"文件超过 128 MiB，未保存正文。",
        _=>"本次操作未完成，请检查文件和可用空间后重试。"
    };
}
