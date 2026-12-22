using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private PaperView[] catalog=[],trash=[];
    private string filter="all";
    private string? tag,stateFilter;
    private enum LibrarySort { Default, Title, Newest, Oldest, Author }
    private LibrarySort order;
    private static readonly string[] SortLabels=["默认顺序","题名升序","年份从新到旧","年份从旧到新","作者升序"];
    private bool rendering;
    private int generation;
    private static readonly string[] States=["Unread","Reading","Read","Paused"];
    private static readonly string[] StateLabels=["待读","在读","已读","暂搁"];
    private static string[] LabelsFor(PaperView p)=>Regex.Matches(p.Fields.Note,@"(?<!\S)#([\p{L}\p{N}_-]{1,32})")
        .Select(m=>m.Groups[1].Value).Distinct().ToArray();
    private static string Dot(string text)=>text.Length==0?"Transparent":
        text=="精读"?"#1863BB":text=="综述"?"#846BC1":text=="待复现"?"#0B9276":
        new[]{"#2275BF","#068477","#8866C0","#CC8438","#CB5A69"}[text.Sum(c=>(int)c)%5];
    private sealed record ProjectLine(ProjectRef Project,int Count)
    {
        public string Indented=>new string('　',Project.Path.Split(" / ").Length-1)+Project.Name;
    }
    private sealed record TagLine(string Name,int Count,string Color);
    private sealed record PaperLine(PaperView Paper,string Project)
    {
        private readonly string[] tags=LabelsFor(Paper);
        public string Labels=>tags.Length==0?"未添加":string.Join("  ·  ",tags);
        public string Tag=>tags.FirstOrDefault()??"";
        public string Mark=>Dot(Tag);
        public string Meta
        {
            get
            {
                string meta=string.Join("  ·  ",new[]{Paper.Fields.Authors,Paper.Fields.Year?.ToString(),Paper.Fields.Venue}
                    .Where(s=>!string.IsNullOrWhiteSpace(s)));
                string summary=meta==""?Project:meta;
                return Paper.HitField==""?summary:$"命中{Paper.HitField}   ·   {summary}";
            }
        }
        public string Full=>Paper.AttachmentId!=null?"PDF  ·  "+Paper.Pages+" 页":"待补全文";
        public string Icon=>Paper.AttachmentId!=null?"Pdf":"File";
        public string IconColor=>Paper.AttachmentId!=null?"#CC5650":"#8798AC";
        public string Source=>WorkspaceModel.Label(Paper.Fields.Source);
        public bool Started=>Paper.Last!=null && Paper.Pages>0;
        public int Percent=>Started?(int)Math.Round(100d*Paper.Last!.Page/Paper.Pages):0;
        public string State=>StateLabels[Math.Max(0,Array.IndexOf(States,Paper.ReadingState))]+(Started?$"  {Percent}%":"");
    }
    private PaperLine Row(PaperView p)=>new(p,p.Projects.Length==0?"收件箱":string.Join("、",p.Projects.Select(vm.ProjectName)));
    private PaperView? SelectedPaper=>(Local.SelectedItem as PaperLine)?.Paper;
    private PaperView? Inspected=>pane==0?SelectedPaper:vm.Current is {} p?
        catalog.FirstOrDefault(x=>x.Id==p.Id)??p:null;

    private async Task ReloadCatalogAsync(string? select=null)
    {
        int seq=++generation;
        await RefreshFoldersAsync();
        var all=await library.ListAsync(false);
        var deleted=filter=="trash"?await library.ListAsync(true):[];
        if(seq!=generation)return;
        catalog=all;
        hits=null;
        trash=deleted;
        if(vm.Scope!=null && filter=="all" && !started)filter="project";
        RenderLibrary(select);
    }
    private void RenderLibrary(string? select=null)
    {
        var explicitSelection=select;
        select??=SelectedPaper?.Id;
        rendering=true;
        try
        {
            if(!ReferenceEquals(facetSource,catalog))
            {
                var counts=catalog.SelectMany(p=>p.Projects).CountBy(p=>p).ToDictionary();
                projectLines=vm.Projects.Select(p=>new ProjectLine(p,counts.GetValueOrDefault(p.Id))).ToArray();
                tagLines=catalog.SelectMany(LabelsFor).GroupBy(t=>t).OrderByDescending(g=>g.Count())
                    .Select(g=>new TagLine(g.Key,g.Count(),Dot(g.Key))).ToArray();
                facetSource=catalog;
            }
            var projects=projectLines;
            Projects.ItemsSource=projects;
            Projects.SelectedItem=filter=="project"?projects.FirstOrDefault(p=>p.Project.Id==vm.Scope?.Id):null;
            var labels=tagLines;
            Tags.ItemsSource=labels;
            Tags.SelectedItem=labels.FirstOrDefault(t=>t.Name==tag);
            TagHint.Visibility=Show(labels.Length==0);
            AllCount.Text=catalog.Length.ToString();
            MissingCount.Text=catalog.Count(p=>p.AttachmentId==null).ToString();
            InboxCount.Text=catalog.Count(p=>p.Projects.Length==0).ToString();
            Highlight(AllNav,filter=="all");Highlight(InboxNav,filter=="inbox");
            Highlight(MissingNav,filter=="missing");Highlight(HistoryNav,filter=="recent");Highlight(TrashNav,filter=="trash");
            LibraryTitle.Text=filter switch{"trash"=>"回收站","project"=>vm.Scope?.Name,"recent"=>"最近阅读","inbox"=>"收件箱",
                "missing"=>"待补全文","tag"=>"#"+tag,_=>"全部文献"};
            LibraryTitle.ToolTip=LibraryTitle.Text;
            string term=LibraryQuery.Text.Trim();
            IEnumerable<PaperView> items=filter switch
            {
                "trash"=>trash,"project"=>catalog.Where(p=>p.Projects.Contains(vm.Scope?.Id)),
                "tag"=>catalog.Where(p=>LabelsFor(p).Contains(tag)),
                "recent"=>catalog.Where(p=>p.Last!=null).OrderByDescending(p=>p.LastRead),
                "inbox"=>catalog.Where(p=>p.Projects.Length==0),
                "missing"=>catalog.Where(p=>p.AttachmentId==null),_=>catalog
            };
            if(stateFilter!=null)items=items.Where(p=>p.ReadingState==stateFilter);
            if(yearFilter!=null)items=items.Where(p=>p.Fields.Year==yearFilter);
            if(fullFilter!=null)items=items.Where(p=>(p.AttachmentId!=null)==fullFilter);
            if(extraTag!=null)items=items.Where(p=>LabelsFor(p).Contains(extraTag));
            if(term!="")
            {
                if(hits==null || term!=hitTerm)SetHits(term,MatchFields(catalog,trash,term,default));
                items=items.Where(p=>hits!.ContainsKey(p.Id)).Select(p=>p with {HitField=hits![p.Id]});
                if(order==LibrarySort.Default)items=items.OrderBy(p=>p.HitField switch{"DOI"=>0,"题名"=>1,"作者"=>2,_=>3});
            }
            items=order switch
            {
                LibrarySort.Title=>items.OrderBy(p=>p.Title,StringComparer.CurrentCultureIgnoreCase),
                LibrarySort.Author=>items.OrderBy(p=>p.Fields.Authors=="").ThenBy(p=>p.Fields.Authors,StringComparer.CurrentCultureIgnoreCase).ThenBy(p=>p.Title),
                LibrarySort.Newest=>items.OrderByDescending(p=>p.Fields.Year).ThenBy(p=>p.Title),
                LibrarySort.Oldest=>items.OrderBy(p=>p.Fields.Year??int.MaxValue).ThenBy(p=>p.Title),
                _=>items
            };
            if(term=="" && order==LibrarySort.Default && demo!=null && filter is "all" or "project")
                items=items.OrderByDescending(p=>p.Title==A);
            var visible=items.ToArray();
            resultPages=Math.Max(1,(visible.Length+49)/50);
            if(explicitSelection!=null)
            {
                int n=Array.FindIndex(visible,x=>x.Id==explicitSelection);
                if(n>=0)resultIndex=n/50;
            }
            resultIndex=Math.Clamp(resultIndex,0,resultPages-1);
            PageControls.Visibility=Show(resultPages>1);
            ResultPage.Text=$"{resultIndex+1} / {resultPages}";
            var rows=visible.Skip(resultIndex*50).Take(50).Select(Row).ToList();
            Local.ItemsSource=rows;
            Local.SelectedItem=rows.FirstOrDefault(p=>p.Paper.Id==select)??rows.FirstOrDefault();
            CountLabel.Text=visible.Length+" 篇";
            EmptyLibrary.Visibility=Show(rows.Count==0);
            EmptyMessage.Text=term!="" || stateFilter!=null?"没有匹配的文献":filter=="trash"?"回收站为空":"这里还没有文献";
            FilterButton.Content=stateFilter==null?"筛选":StateLabels[Array.IndexOf(States,stateFilter)];
            bool refined=yearFilter!=null || fullFilter!=null || extraTag!=null;
            if(refined)FilterButton.Content="已筛选";
            FilterButton.ToolTip="阅读状态、年份、标签、全文和排序   ·   "+SortLabels[(int)order];
            Highlight(FilterButton,refined || stateFilter!=null || order!=LibrarySort.Default);
        }
        finally{rendering=false;}
        RefreshInspector();
    }
    private void SelectFilter(string choice,ProjectRef? project=null,string? label=null)
    {
        vm.Reset();vm.Scope=project;
        filter=choice;tag=label;stateFilter=null;
        ClearRefinements();
        singleNav=singleDetail=false;
        LibraryQuery.Clear();
        RenderLibrary();
        if(choice=="trash")Run(()=>ReloadCatalogAsync());
        Layout();
        Fade(Local,130);
    }
    private void ChangeProject(object s,SelectionChangedEventArgs e)
    {
        if(!rendering && Projects.SelectedItem is ProjectLine line)SelectFilter("project",line.Project);
    }
    private void TagClick(object s,SelectionChangedEventArgs e)
    {
        if(!rendering && Tags.SelectedItem is TagLine line)SelectFilter("tag",label:line.Name);
    }
    private void FilterClick(object s,RoutedEventArgs e)=>SelectFilter(s==MissingNav?"missing":s==InboxNav?"inbox":
        s==TrashNav?"trash":s==HistoryNav?"recent":"all");
    private void NewProjectClick(object s,RoutedEventArgs e)
    {
        ProjectInput.Visibility=Show(!ProjectInput.IsVisible);
        if(ProjectInput.IsVisible)ProjectNameBox.Focus();
    }
    private void ProjectKey(object s,KeyEventArgs e)
    {
        if(e.Key!=Key.Enter)return;
        e.Handled=true;
        if(!e.IsRepeat)CreateProjectClick(s,e);
    }
    private void CreateProjectClick(object s,RoutedEventArgs e)=>Run(async ()=>{
        string name=ProjectNameBox.Text.Trim();
        if(name=="" || vm.Projects.Any(p=>p.ParentId==null && p.Name==name)){vm.Message="请填写一个尚未使用的课题名称。";return;}
        var project=await library.CreateProjectAsync(name);
        vm.Projects=await library.ProjectsAsync();
        await ReloadCatalogAsync();
        ProjectNameBox.Clear();
        ProjectInput.Visibility=Visibility.Collapsed;
        SelectFilter("project",project);
        vm.Message="课题已创建，可导入文献或手动收录。";
    });
    private int queryVersion;
    private void LibraryQueryChanged(object s,TextChangedEventArgs e)=>Run(async ()=>{
        int seq=++queryVersion;
        resultIndex=0;
        queryCancel?.Cancel();
        using var cancel=new CancellationTokenSource();
        queryCancel=cancel;
        Placeholder.Visibility=Show(LibraryQuery.Text=="");
        SearchHint.Visibility=Show(QueryPanel.Width>285 && LibraryQuery.Text=="");
        ResetSearch.Visibility=Show(LibraryQuery.Text!="");
        string term=LibraryQuery.Text.Trim();
        var active=catalog;
        var deleted=trash;
        try
        {
            await Task.Delay(110,cancel.Token);
            if(pane!=0)return;
            if(term!="")
            {
                var found=await Task.Run(()=>MatchFields(active,deleted,term,cancel.Token),cancel.Token);
                if(seq!=queryVersion || pane!=0)return;
                if(ReferenceEquals(active,catalog) && ReferenceEquals(deleted,trash))SetHits(term,found);
            }
            if(seq==queryVersion && pane==0)RenderLibrary();
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){return;}
        finally{if(queryCancel==cancel)queryCancel=null;}
    });
    private void ClearQuery(object s,RoutedEventArgs e){LibraryQuery.Clear();LibraryQuery.Focus();}
    private void LibrarySelection(object s,SelectionChangedEventArgs e)
    {
        if(rendering || pane!=0)return;
        if(editorId!=SelectedPaper?.Id && edits.Count>0)Run(FlushNotesAsync);
        RefreshInspector();
        Fade(notes?Notes:Details,125);
    }
    private void LibraryKey(object s,KeyEventArgs e)
    {
        if(e.Key==Key.Enter){if(!e.IsRepeat)OpenLocal(s,e);e.Handled=true;}
        if(e.Key==Key.Delete && SelectedPaper?.Deleted==null)Run(ChangeTrashAsync);
    }
    private void OpenLocal(object s,RoutedEventArgs e)
    {
        if(SelectedPaper is not {} p)return;
        if(p.Deleted!=null || p.AttachmentId==null){ShowDetails(s,e);return;}
        if(!ready){SettingsClick(s,e);return;}
        vm.Reset();
        Run(()=>OpenAsync(p));
    }
    private void DetailAction(object s,RoutedEventArgs e)
    {
        if(Inspected?.Deleted!=null)Run(ChangeTrashAsync);
        else if(!ready)SettingsClick(s,e);
        else if(Inspected?.AttachmentId==null)AttachSelected(s,e);
        else if(pane==1)ViewReading(s,e);
        else OpenLocal(s,e);
    }
    private void AttachSelected(object s,RoutedEventArgs e)=>Run(async ()=>{
        var p=Inspected;
        if(p==null || p.Deleted!=null){vm.Message="请选择资料库中的论文。";return;}
        RequireReader();
        var choice=AttachmentChoice.Capture(p,vm.Scope is {} scope && p.Projects.Contains(scope.Id)?scope.Id:null,vm.Origin?.ContextId);
        var dialog=new OpenFileDialog {Filter="PDF 或 CAJ|*.pdf;*.caj|所有文件|*.*",Title="补充全文 · "+p.Title};
        if(dialog.ShowDialog(this)!=true)return;
        await TransferAsync(library.Import(dialog.FileName),Site.Local,choice:choice);
    });
    private async Task ChangeTrashAsync()
    {
        if(Inspected is not {} p)return;
        bool deleting=p.Deleted==null;
        if(deleting && MessageBox.Show(this,$"将「{p.Title}」移至回收站？可随时恢复，原始文件将保留。",
            "移至回收站",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
        await FlushNotesAsync();
        if(vm.Current?.Id==p.Id)await RememberAsync();
        var current=deleting?await library.GetAsync(p.Id):p;
        if(current==null)return;
        await library.SetTrashedAsync(p.Id,current.Revision,deleting);
        if(deleting)await ForgetPaperTabsAsync(p.Id);
        await vm.RefreshAsync();
        await ReloadCatalogAsync();
        Navigate(0);
        vm.Message=deleting?"已移至回收站，可在左侧回收站恢复。":"已恢复到原课题。";
    }
    private static ContextMenu Menu(object anchor,IEnumerable<(string Title,Action Action)> actions)
    {
        var menu=new ContextMenu{PlacementTarget=(UIElement)anchor,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
        foreach(var (title,action) in actions)
        {
            var option=new MenuItem{Header=title};
            option.Click+=(_,_)=>action();
            menu.Items.Add(option);
        }
        menu.IsOpen=true;
        return menu;
    }
    private void ApplySort(LibrarySort sort)
    {
        order=sort;
        RenderLibrary();
        if(Local.Items.Count>0)Local.ScrollIntoView(Local.Items[0]);
    }
    private void FilterOptions(object s,RoutedEventArgs e)
    {
        var options=new List<(string Title,Action Action)>();
        options.Add(("组合筛选…",RefineResults));
        options.Add(("重置筛选",()=>{ClearRefinements();stateFilter=null;RenderLibrary();}));
        foreach(int i in Enumerable.Range(-1,5))
        {
            var value=i<0?null:States[i];
            options.Add(((stateFilter==value?"✓   ":"　 ")+(i<0?"全部状态":StateLabels[i]),()=>{stateFilter=value;RenderLibrary();}));
        }
        foreach(var sort in Enum.GetValues<LibrarySort>())
            options.Add(((order==sort?"✓   ":"　 ")+"排序 · "+SortLabels[(int)sort],()=>ApplySort(sort)));
        Menu(s,options);
    }
    private void LibraryOptions(object s,RoutedEventArgs e)
    {
        var actions=new List<(string,Action)>();
        if(Inspected is {} p)
        {
            actions.Add(("查看详情",()=>ShowDetails(s,e)));
            if(p.Deleted==null)
            {
                actions.Add(("校对题录",()=>EditSelected(s,e)));
                actions.Add(("文件与版本",()=>VersionsClick(s,e)));
                actions.Add(("查重与合并",()=>CompareClick(s,e)));
                actions.Add(("整理课题和标签",()=>OrganizeClick(s,e)));
                actions.Add(($"导出引文…  ({Selection().Length} 篇)",()=>Run(ExportSelectionAsync)));
                actions.Add(("阅读笔记",()=>ShowNotes(s,e)));
                actions.Add(("补充全文",()=>AttachSelected(s,e)));
            }
            else
            {
                actions.Add(("永久清除…",()=>Run(()=>PurgeSelectedAsync(p))));
            }
            actions.Add((p.Deleted==null?"移至回收站":"恢复到原课题",()=>Run(ChangeTrashAsync)));
        }
        if(filter=="trash") actions.Add(("重试未完成的文件清理",()=>Run(async ()=>vm.Message=$"待清理文件 {await library.CleanupAsync()} 份。")));
        if(filter=="project") actions.Add(("管理当前课题",()=>ProjectOptions(s,e)));
        actions.Add(("手动收录",()=>CollectClick(s,e)));
        actions.Add(("导入引文",()=>CitationClick(s,e)));
        actions.Add(("恢复草稿",()=>RecoverDraft(s,e)));
        actions.Add(("任务中心",()=>JobsClick(s,e)));
        actions.Add(("设置",()=>SettingsClick(s,e)));
        Menu(s,actions);
    }
}
