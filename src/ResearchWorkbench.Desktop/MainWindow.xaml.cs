using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow : Window
{
    private const string A="Reading Diffusion Trajectories";
    private const string B="Measuring Drift in Diffusion Models";
    private readonly IWorkspace library;
    private readonly IAudit audit;
    private readonly AccessPolicy policy;
    private readonly IApprovedFetch client;
    private readonly byte[]? demo;
    private readonly WorkspaceModel vm;
    private readonly Dictionary<Site,SiteBrowser> browsers=[];
    private readonly Dictionary<string,CancellationTokenSource> running=[];
    private readonly PdfBridge reader, validator;
    private readonly string? runtime;
    private Site Provider => Providers.SelectedValue is Site selected?selected:Site.Local;
    private SiteBrowser? Browser=>browsers.GetValueOrDefault(Provider);
    private bool started,expanded,exit,exiting,saving,ready;
    private int pane;
    
    private PaperView? duplicate;
    private string? comparison;
    private string SettingsFile=>Path.Combine(library.Paths.Home,"sources.txt");
    private static string Sample(string name)=>Path.Combine(AppContext.BaseDirectory,"Samples",name);

    public MainWindow(IWorkspace library,IAudit audit,string? runtime,AccessPolicy policy,IApprovedFetch client,byte[]? demo)
    {
        this.library=library;
        this.audit=audit;
        this.policy=policy;
        this.client=client;
        this.demo=demo;
        this.runtime=runtime;
        vm=new(library);
        InitializeComponent();
        WindowCorners.Attach(this);
        DataContext=vm;
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        ConfigureShell();
        reader=new(Reader,library.Paths.Profile("Reader"));
        validator=new(Validator,library.Paths.Profile("Reader"));
        reader.Annotate+=(action,quote,shape)=>Run(()=>SaveMarkAsync(action,quote,shape));
        reader.TooLarge+=()=>vm.Message="请缩短所选范围再标注。";
        reader.VisiblePageChanged+=()=>{if(!opening && vm.Current!=null)UpdateReaderTools();};
        reader.ToolChanged+=ToolState;
        reader.PaperForAttachment=attachment=>vm.Current?.AttachmentId==attachment?vm.Current.Id:null;
        reader.EditorSaved+=(input,mark,reply)=>Run(()=>SaveEditorAsync(input,mark,reply));
        reader.EraseRequested+=hits=>Run(()=>EraseStrokesAsync(hits));
        reader.FindPage+=page=>Move(page-reader.Position.Page,0);
        reader.CloseRequested+=CloseActiveReadingTab;
        vm.PropertyChanged+=(_,e)=>TrackCitation(e.PropertyName);
        reader.Selected+=(text,shape)=>{
            if((pane!=1 && pane!=2) || opening || vm.Current==null)return;
            vm.Query=text;
        };
        reader.SelectionAction+=(action,text)=>Run(()=>{
            if(vm.Current==null || !Reader.IsVisible)return Task.CompletedTask;
            if(action=="copy"){Clipboard.SetText(text);vm.Message="已复制选中文本。";}
            else
            {
                excerpt=(vm.Current.Id,reader.Position,text,vm.Current!.AttachmentId!);
                if(vm.Origin?.Original?.Id==vm.Current.Id)vm.Reset();
                ShowNotes(this,new());
                AddExcerpt(this,new());
            }
            return Task.CompletedTask;
        });
        reader.Link+=url=>{
            var verdict=policy.Decide(new(Site.Local,Purpose.PdfLink,url,"Document","Reader"));
            vm.Message=$"已阻止 PDF 外链 · {verdict.Host}。原文已保留。";
            audit.Record(EventName.Blocked,Failure.PolicyDenied);
        };
        Mode.Text=demo!=null?"独立样例库":"本地资料库";
        Health.Text=$"版本 {typeof(App).Assembly.GetName().Version!.ToString(3)} · 策略 2 · {Mode.Text}\nSQLite / FTS5 已就绪\n"+
            (runtime==null?WorkspaceModel.Explain(Failure.RuntimeMissing):"WebView2 "+runtime);
    }

    public async Task StartAsync(bool offline=false)
    {
        
        await LoadPreferencesAsync();
        if(File.Exists(SettingsFile))
            foreach(string key in await File.ReadAllLinesAsync(SettingsFile))
                if(Enum.TryParse<Site>(key,out var site) && site is Site.Scholar or Site.Cnki) policy.Enable(site,false);
        Scholar.IsChecked=policy.Enabled(Site.Scholar);
        Cnki.IsChecked=policy.Enabled(Site.Cnki);
        UpdateShortcuts();
        var options=new Dictionary<Site,string>();
        if(demo!=null) options.Add(Site.Fixture,"受控样例");
        options.Add(Site.Scholar,"Google Scholar");
        options.Add(Site.Cnki,"中国知网");
        Providers.ItemsSource=options;
        Providers.SelectedValue=demo!=null?Site.Fixture:policy.Enabled(Site.Scholar)?Site.Scholar:policy.Enabled(Site.Cnki)?Site.Cnki:options.Keys.First();
        vm.Projects=await library.ProjectsAsync();
        vm.Scope=vm.Projects.FirstOrDefault(x=>x.Name=="扩散模型");
        await vm.RefreshAsync();
        await ReloadCatalogAsync();
        if (runtime==null)
        {
            Empty.Text=vm.Message=WorkspaceModel.Explain(Failure.RuntimeMissing);
            started=true;
            return;
        }
        vm.Message="正在载入本地阅读器…";
        try {await Task.WhenAll(reader.StartAsync(offline),validator.StartAsync(offline));}
        catch(Exception ex) when (!offline && ex is TimeoutException or System.Runtime.InteropServices.COMException or Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException)
        {
            audit.Record(EventName.RuntimeMissing,Failure.RuntimeMissing);
            Health.Text+="\n阅读器加载失败。";
            Empty.Text=vm.Message=WorkspaceModel.Explain(Failure.RuntimeMissing);
            started=true;
            return;
        }
        ready=true;
        await reader.SetAppearanceAsync(App.IsDark,Motion.IsChecked!=true);
        await validator.SetAppearanceAsync(App.IsDark,Motion.IsChecked!=true);
        await library.RecoverAsync(validator.InspectAsync,default);
        if(demo!=null && (!File.Exists(Path.Combine(library.Paths.Library,".restored")) ||
            catalog.Any(p=>p.Title==A && p.AttachmentId!=null)))
        {
            var original=catalog.FirstOrDefault(p=>p.Title==A);
            if(original==null && (await library.ListAsync(true)).Any(p=>p.Title==A))
            {
                started=true;
                vm.Message="样例 A 已移至回收站，可在文献库中恢复。";
                return;
            }
            string id=original?.Id ?? (await library.SaveAsync(new(Keys.New(),new(A,"Lin Chen; Ming Li",2025,Note:"第 7 页中引用了另一篇关于模型漂移的论文。\n\n#精读 #扩散模型",Source:Site.Fixture,Venue:"Working Notes"),vm.Scope?.Id))).PaperId!;
            if(original?.AttachmentId==null)
            {
                var target=new Target(id,original?.Revision??1,vm.Scope?.Id);
                var job=await library.AcceptAsync(new(Keys.New(),target,Site.Local),library.Import(Sample("A/paper.pdf")),validator.InspectAsync,default);
                if(job.State!=Stage.Complete) throw new WorkbenchException(job.Error??Failure.InvalidPdf);
            }
            if(original==null && catalog.Length==0)
            {
                var demoPaper=await library.GetAsync(id);
                await library.UpdateReadingAsync(id,demoPaper!.Fields.Note,demoPaper.Fields.Note,"Reading");
                foreach(var item in new Citation[]{
                    new("Noise Schedules for Stable Image Synthesis","Kai Wang et al.",2025,Note:"#待复现",Source:Site.Fixture,Venue:"Vision Workshop"),
                    new("扩散模型中的条件控制方法","陆文; 林月",2024,Note:"#综述",Source:Site.Fixture,Venue:"样例文集"),
                    new("A Practical Guide to Diffusion Sampling","Sora Lee",2025,Source:Site.Fixture,Venue:"Lab Notes"),
                    new("低秩微调与图像风格迁移","罗安; 张扬",2025,Note:"#精读",Source:Site.Fixture,Venue:"图像研究"),
                    new("噪声调度与生成质量的关系","周然; 李思",2024,Note:"#方法对比",Source:Site.Fixture,Venue:"研究笔记"),
                    new("Latent Representations Across Timesteps","M. Lin; J. Wu",2025,Note:"#待复现 #扩散模型",Source:Site.Fixture,Venue:"Sample Workshop"),
                    new("扩散模型的采样效率与误差分析","陈雨",2026,Note:"#方法对比",Source:Site.Fixture,Venue:"样例文集"),
                    new("Evaluating Image Generation Consistency","T. Chen",2024,Note:"#精读",Source:Site.Fixture,Venue:"Working Notes")})
                    await library.SaveAsync(new(Keys.New(),item,vm.Scope?.Id));
            }
            original=(await library.GetAsync(id))!;
            await OpenAsync(original,original.Last??new(7,1.25,0,.15));
            await RememberAsync();
            await ReloadCatalogAsync(id);
            await vm.RefreshAsync();
            vm.Message="选词只查本地。可直接打开网站首页，在网页里自己搜索。";
        }
        else
        {
            var recent=vm.Recent.FirstOrDefault(p=>p.Last!=null);
            if(recent!=null) await OpenAsync(recent);
            vm.Message="本地就绪。可以检索或收录题名。";
        }
        started=true;
        Layout();
    }

    private async void Run(Func<Task> work)
    {
        if(exiting) return;
        try { await work(); }
        catch(Exception ex)
        {
            var code=ex is WorkbenchException w?w.Code:ex is TimeoutException?Failure.TimedOut:Failure.WriteFailed;
            audit.Record(EventName.Error,code);
            vm.Message=WorkspaceModel.Explain(code);
        }
    }
    private void RequireReader()
    {
        if(!ready) throw new WorkbenchException(Failure.RuntimeMissing);
    }
    private async Task RememberAsync()
    {
        if(vm.Current?.AttachmentId is string id)
        {
            await library.RememberAsync(id,reader.Position);
            var tab=readingTabs.FirstOrDefault(t=>t.Paper.AttachmentId==id);
            if(tab!=null){tab.Paper=vm.Current;tab.Position=reader.Position;}
        }
    }
    private async Task OpenAsync(PaperView? paper,Position? position=null)
    {
        if(paper?.AttachmentId==null) {vm.Message="没有可读正文。可在浏览器面板选择条目并补充全文。";return;}
        RequireReader();
        if(reader.HasEditor && reader.Active!=paper.AttachmentId){ShowEditingMark();return;}
        int request=++openRequest;
        await renderGate.WaitAsync();
        if(request!=openRequest || exiting){renderGate.Release();return;}
        if(reader.HasEditor && reader.Active!=paper.AttachmentId){renderGate.Release();ShowEditingMark();return;}
        opening=true;
        int previous=pane;
        try
        {
            bool same=vm.Current?.AttachmentId==paper.AttachmentId && reader.Active==paper.AttachmentId;
            // PDF.js draws on animation frames. A collapsed WebView is suspended by Chromium.
            Reader.Visibility=Visibility.Visible;
            if(pane!=1 || singleDetail || singleNav){notes=true;Navigate(1);}
            if(!same)
            {
                await FlushNotesAsync();
                await RememberAsync();
                var data=await library.ReadAsync(paper.AttachmentId);
                var existing=readingTabs.FirstOrDefault(t=>t.Paper.AttachmentId==paper.AttachmentId);
                var saved=position??existing?.Position;
                if(saved==null)
                    saved=(await library.VersionsAsync(paper.Id)).FirstOrDefault(v=>v.Id==paper.AttachmentId)?.Last;
                await reader.OpenAsync(data,saved??paper.Last??new());
            }
            else if(position!=null && position!=reader.Position) await reader.MoveAsync(position);
            if(!same)VersionLabel.Text="PDF";
            vm.Current=paper;
            vm.DocumentTitle=paper.Title;
            RegisterReadingTab(paper,reader.Position);
            UpdateReaderTools();
            await LoadMarksAsync(paper.Id);
            vm.Message=reader.HasText?"正在阅读本地 PDF":"本页无可选文字，可使用区域批注或手动输入题名。";
            Layout();
            RefreshInspector();
            if(pane==1)Reader.Focus();
        }
        catch
        {
            if(vm.Current==null)Reader.Visibility=Visibility.Hidden;
            Navigate(previous);
            throw;
        }
        finally {opening=false;renderGate.Release();}
    }
    private bool opening;
    private readonly SemaphoreSlim renderGate=new(1);
    private int openRequest;
    private void Move(int delta,double zoom)=>Run(async ()=>{
        if(vm.Current==null)return;
        var p=reader.Position;
        await OpenAsync(vm.Current,p with {Page=Math.Clamp(p.Page+delta,1,reader.Pages),Scale=Math.Clamp(p.Scale+zoom,.5,3),Y=delta==0?p.Y:0});
    });
    private void Previous(object s,RoutedEventArgs e)=>Move(-1,0);
    private void Next(object s,RoutedEventArgs e)=>Move(1,0);
    private void ZoomIn(object s,RoutedEventArgs e)=>Move(0,.25);
    private void ZoomOut(object s,RoutedEventArgs e)=>Move(0,-.25);
    private void OpenClick(object s,RoutedEventArgs e)=>Run(async ()=>{vm.Capture(reader.Position);await OpenAsync(vm.Selected);});
    private async Task ReturnAsync()
    {
        if(LibraryBrowserVisible){CloseLibraryBrowser();return;}
        var origin=vm.Origin;
        if(origin?.Original is PaperView original)
        {
            vm.Scope=vm.Projects.FirstOrDefault(p=>p.Id==origin.ProjectId);
            await OpenAsync(original,origin.Position);
        }
        else Navigate(vm.Current==null?0:1);
        vm.Reset();
        Layout();
        if(pane==1)Reader.Focus();
    }
    private void ReturnClick(object s,RoutedEventArgs e)=>Run(ReturnAsync);
    private void SidePane(int index=0)=>Navigate(2+index);
    private void ShowSide(object s,RoutedEventArgs e)
    {
        if(InTrash){vm.Message="请返回文献库使用浏览器。";return;}
        if(pane==0)
        {
            if(!libraryBrowser){vm.Reset();vm.Capture(reader.Position,true);}
            libraryBrowser=true;expanded=false;resumeBrowser=false;singleNav=singleDetail=false;
            Layout();
        }
        else
        {
            vm.Capture(reader.Position);
            expanded=false;
            SidePane();
        }
        if(Browser!=null) Browser.View.Focus();
        else AddressBox.Focus();
    }
    private void ShowLibrary(object s,RoutedEventArgs e)=>Run(async ()=>{
        vm.Reset();
        vm.Message="在文献库中查找或整理本地资料。";
        notes=false;
        Navigate(0);
        Local.Focus();
        await RememberAsync();
        await ReloadCatalogAsync();
    });
    private Review? editing;
    private void Edit(Citation fields,Review? update=null,Transfer? pending=null,string[]? projectIds=null)
    {
        if(saving){vm.Message="请等待当前文献保存完成。";return;}
        vm.Capture(reader.Position,pane==0 || pane==6 && toolParent==0);
        editing=update;
        pendingForEdit=pending;
        editParent=pane;
        vm.Message="请核对论文信息及所属课题，确认后保存。";
        citationDraft=null;
        vm.Edit(fields,pending==null?vm.ProjectId:FindProject(pending.ProjectId)?.Id,projectIds);
        ShowCitationProjects();
        EditorTitle.Text=update!=null?"编辑文献信息":batchManual?"手动收录":revising!=null?"核对导入文献":"收录与校对";
        EditorFileSummary.Visibility=Show(revising!=null);
        EditorFileSummary.Text=revising is {} candidate?$"来源：{candidate.Filename}    原题名：{candidate.OriginalTitle??candidate.Title}":"";
        BeginCitationDraft();
        IncludeSample.Visibility=Show(demo!=null && fields.Source==Site.Fixture && fields.Title==B);
        IncludeSample.IsChecked=false;
        IncludeChanged(this,new());
        if(update!=null){IncludeSample.Visibility=Visibility.Collapsed;SaveButton.Content="保存修改";vm.Message="修改基本信息与课题标签，保留附件、笔记及阅读进度。";}
        else if(revising!=null || batchManual){IncludeSample.Visibility=Visibility.Collapsed;SaveButton.Content="保存到导入列表";vm.Message="只保存预览设置，确认导入后才正式收录。";}
        EditScroll.ScrollToTop();
        duplicate=null;
        Duplicate.Visibility=Visibility.Collapsed;
        ReuseCitation.Content=revising!=null || batchManual?"复用并加入列表":"定位并复用";
        SeparateCitation.Content=revising!=null || batchManual?"独立保留并加入列表":"独立保留";
        SidePane(1);
    }
    private void CollectClick(object s,RoutedEventArgs e)
    {
        if(InTrash || saving)return;
        if(pane==6)
        {
            if(batchBusy)return;
            revising=null;batchManual=true;
            Edit(new("",Source:Site.Local),projectIds:batchProjectIds);
        }
        else if(BrowserContext && Provider==Site.Fixture && Browser!=null && (vm.Query==B || vm.Query==""))
            Edit(library.ParseCitation(File.ReadAllText(Sample("citation.bib")),Site.Fixture));
        else if(BrowserContext && Browser is not null)
        {
            Edit(new("",Source:Site.Local));
            vm.Message="请填写或粘贴题名。也可以返回网页，选中题名后右键收录。";
        }
        else Edit(new(BrowserContext?vm.Query:LibraryQuery.Trim(),Source:Site.Local));
        TitleEdit.Focus();
    }
    private void CitationClick(object s,RoutedEventArgs e)=>BatchClick(s,e);
    private (string Id,string? Parent)? collected;
    private void IncludeChanged(object s,RoutedEventArgs e)=>SaveButton.Content=IncludeSample.Visibility!=Visibility.Visible?
        "保存题录":IncludeSample.IsChecked==true?"收入课题":"仅存题录";
    private void ShowCollected(object s,RoutedEventArgs e)=>Run(async ()=>{
        if(collected is not {} last || await library.GetAsync(last.Id) is not PaperView item)
        {vm.Message="条目已移走，可在回收站查看。";return;}
        vm.Capture(reader.Position);
        vm.Query=item.Title;
        await vm.RefreshAsync(item.Id);
        await LocateSearchResultAsync(item);
    });
    private string Draft=>System.Text.Json.JsonSerializer.Serialize(new {vm.Title,vm.Authors,vm.Year,vm.Venue,vm.Doi,vm.Note,vm.CitationProjectIds,vm.CitationTags,vm.Volume,vm.Issue,vm.Pages,vm.AbstractText});
    private async Task SaveAsync(bool reuse=false,bool separate=false)
    {
        if(saving)return;
        saving=true;
        SaveButton.IsEnabled=false;
        EditorPane.IsEnabled=false;
        bool libraryCollection=editParent==0 && libraryBrowser;
        bool withPdf=IncludeSample.Visibility==Visibility.Visible && IncludeSample.IsChecked==true && vm.Title==B;
        try
        {
            if(revising!=null || batchManual){await StageCitationAsync(reuse,separate);return;}
            if((reuse||separate) && comparison!=Draft) {duplicate=null;reuse=separate=false;}
            var result=await vm.SaveAsync(reuse?duplicate:null,separate,editing);
            if(result.PaperId!=null && result.Duplicate==null)await CompleteCitationAsync();
            if(editing!=null)
            {
                var id=editing.Id;
                editing=null;
                await SyncChangesAsync(id);
                Navigate(editParent);
                if(editParent==0 && SelectedPaper?.Id!=id)
                {
                    SelectFilter("all");
                    await ReloadCatalogAsync(id);
                }
                vm.Message="已更新文献信息及所属课题。";
                return;
            }
            duplicate=result.Duplicate;
            Duplicate.Visibility=duplicate!=null?Visibility.Visible:Visibility.Collapsed;
            if(duplicate!=null)
            {
                comparison=Draft;
                ShowDuplicateComparison();
            }
            else
            {
                vm.Message=reuse?"已定位已有论文，原题录和笔记未修改。":"已保存题录，可继续补充全文。";
                collected=(result.PaperId!,vm.Origin?.Original?.Id);
                await ReloadCatalogAsync(libraryCollection?SelectedPaper?.Id:result.PaperId);
                if(editParent==4 && pendingForEdit is {} job)
                {
                    pendingForEdit=null;
                    ShowPending(job.Id);
                    vm.Message="题录已保存。请核对首页后再确认文件归属。";
                    await ReviewPendingAsync(job,result.PaperId);
                }
                else if(libraryCollection)
                {
                    Navigate(0);
                    if(withPdf && vm.Selected?.Id==result.PaperId && vm.Selected?.AttachmentId==null)
                        await TransferAsync(library.OpenLink(new("https://sample.invalid/open"),Site.Fixture,client),Site.Fixture);
                }
                else if(editParent==0 || editParent==6)
                {
                    vm.Reset();
                    LibraryQuery="";
                    stateFilter=null;
                    filter=vm.Scope==null?"all":"project";
                    tag=null;
                    RenderLibrary(result.PaperId);
                    Navigate(0);
                }
                else
                {
                    SidePane();
                    if(withPdf && vm.Selected?.Id==result.PaperId && vm.Selected?.AttachmentId==null)
                        await TransferAsync(library.OpenLink(new("https://sample.invalid/open"),Site.Fixture,client),Site.Fixture);
                }
            }
        }
        finally {saving=false;EditorPane.IsEnabled=true;SaveButton.IsEnabled=true;}
    }
    private void ShowDuplicateComparison()
    {
        if(duplicate==null)return;
        Duplicate.Visibility=Visibility.Visible;
        _=Dispatcher.BeginInvoke(()=>EditScroll.ScrollToBottom());
        var known=new[]{duplicate.Fields.Authors,duplicate.Fields.Year?.ToString(),duplicate.Fields.Doi}.Where(field=>!string.IsNullOrWhiteSpace(field)).ToArray();
        Existing.Text="库内   "+duplicate.Title+"\n"+(known.Length==0?"现有记录仅含题名":string.Join(" · ",known))+"\n\n本次   "+vm.Title+"\n"+
            string.Join(" · ",new[]{vm.Authors,vm.Year,vm.Doi}.Where(v=>v!=""))+
            (duplicate.Fields.Year!=null && vm.Year!="" && vm.Year!=duplicate.Fields.Year.ToString()?"\n年份不一致，请核对版本。":"");
        vm.Message="发现相似题录，尚未新增。请核对后决定。";
    }
    private void SaveClick(object s,RoutedEventArgs e)=>Run(()=>SaveAsync());
    private void ReuseClick(object s,RoutedEventArgs e)=>Run(()=>SaveAsync(true));
    private void SeparateClick(object s,RoutedEventArgs e)=>Run(()=>SaveAsync(false,true));

    private async void ExitRequested(object? sender,CancelEventArgs e)
    {
        if(exit)return;
        e.Cancel=true;
        if(exiting)return;
        if(reader.HasEditor){ShowEditingMark();return;}
        if(protection!=null){vm.Message="请等待资料保护操作完成，或先取消。";return;}
        if(batchBusy || saving || opening || closingTab || loadingPreview || movingPapers || pendingAnnotations>0 || searchActionBusy || localSearchOpening || clearingTasks){vm.Message="当前操作完成后即可退出。";return;}
        if(!(demo!=null && Environment.GetCommandLineArgs().Contains("--smoke")) && batch.Any(c=>c.PaperId==null && c.CanEdit) && MessageBox.Show(this,"导入预览中还有未正式入库的文献。本次退出将清除预览列表，已保存的文献与源文件不受影响。是否退出？","尚有待导入项目",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
        if(running.Count>0 && MessageBox.Show(this,"取消未完成的接收并退出？已进入提交的任务将等待完成。","任务进行中",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        exiting=true;
        try
        {
            foreach(var c in running.Values.ToArray()) c.Cancel();
            while(running.Count>0) await Task.Delay(60);
            await PreserveEditsAsync();
            await RememberAsync();
            foreach(var browser in browsers.Values) await browser.StopAsync(false);
            CloseLocalSearch();
            await ClosePresentationAsync();
            Reader.Dispose();
            Validator.Dispose();
            exit=true;
            await Dispatcher.InvokeAsync(Close);
        }
        catch(Exception) {exiting=false;vm.Message="未能保存进度或关闭会话，请重试。";audit.Record(EventName.Error,Failure.WriteFailed);}
    }
}
