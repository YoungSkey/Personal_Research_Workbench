using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private PaperView[] catalog=[],trash=[];
    private PresentationFileView[] trashedPresentations=[];
    private DataTemplate? normalPaperTemplate;
    private sealed record PresentationTrashLine(PresentationFileView File)
    {
        public string TrashType=>"PPT";
        public string DisplayTitle=>File.Title;
        public string TrashDetail=>$"{File.Format.ToUpperInvariant()} · {File.Bytes/1024d/1024:0.0} MiB · 删除于 {TrashDate(File.DeletedAt)}";
    }
    private static string TrashDate(long? at)=>at is long time?DateTimeOffset.FromUnixTimeMilliseconds(time).ToLocalTime().ToString("yyyy-MM-dd HH:mm"):"未知时间";
    private PresentationFileView? SelectedTrashedPresentation=>InTrash?(Local.SelectedItem as PresentationTrashLine)?.File:null;
    private void TrashTypeChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!rendering && IsLoaded && InTrash){resultIndex=0;RenderLibrary();}
    }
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
        public string Indented=>new string('　',Math.Min(3,Project.Path.Split(" / ").Length-1))+Project.Name;
        public string Tooltip=>Project.Path+(Project.Description==""?"":"\n"+Project.Description);
    }
    private sealed record TagLine(string Name,int Count,string Color);
    private sealed record PaperLine(PaperView Paper,string Project)
    {
        private readonly string[] tags=LabelsFor(Paper);
        public string TrashType=>"文献";
        public string DisplayTitle=>Paper.Title;
        public string TrashDetail=>$"{Project} · 删除于 {TrashDate(Paper.Deleted)}";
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
    private PaperLine Row(PaperView p)=>new(p,p.Projects.Length==0?"未分类文献":string.Join("、",p.Projects.Select(vm.ProjectName)));
    private PaperView? SelectedPaper=>(Local.SelectedItem as PaperLine)?.Paper;
    private PaperView? Inspected=>pane==0?SelectedPaper:vm.Current is {} p?
        catalog.FirstOrDefault(x=>x.Id==p.Id)??p:null;

    private async Task ReloadCatalogAsync(string? select=null)
    {
        int seq=++generation;
        await RefreshFoldersAsync();
        var all=await library.ListAsync(false);
        var deleted=filter=="trash"?await library.ListAsync(true):[];
        var deletedPpt=filter=="trash"?await library.PresentationsAsync(true):[];
        if(seq!=generation)return;
        catalog=all;
        hits=null;
        trash=deleted;
        trashedPresentations=deletedPpt;
        if(vm.Scope!=null && filter=="all" && !started)filter="project";
        RenderLibrary(select);
    }
    private void RenderLibrary(string? select=null)
    {
        var explicitSelection=select;
        select??=SelectedPaper?.Id??SelectedTrashedPresentation?.Id;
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
            LibraryTitle.Text=filter switch{"trash"=>"回收站","project"=>vm.Scope?.Name,"recent"=>"最近阅读","inbox"=>"未分类文献",
                "missing"=>"待补全文","tag"=>"#"+tag,_=>"全部文献"};
            LibraryTitle.ToolTip=LibraryTitle.Text;
            string term=filter=="trash"?"":LibraryQuery.Trim();
            IEnumerable<PaperView> items=filter switch
            {
                "trash"=>trash,"project"=>catalog.Where(p=>p.Projects.Contains(vm.Scope?.Id)),
                "tag"=>catalog.Where(p=>LabelsFor(p).Contains(tag)),
                "recent"=>catalog.Where(p=>p.Last!=null).OrderByDescending(p=>p.LastRead),
                "inbox"=>catalog.Where(p=>p.Projects.Length==0),
                "missing"=>catalog.Where(p=>p.AttachmentId==null),_=>catalog
            };
            if(filter!="trash")
            {
                if(stateFilter!=null)items=items.Where(p=>p.ReadingState==stateFilter);
                if(yearFilter!=null)items=items.Where(p=>p.Fields.Year==yearFilter);
                if(fullFilter!=null)items=items.Where(p=>(p.AttachmentId!=null)==fullFilter);
                if(extraTag!=null)items=items.Where(p=>LabelsFor(p).Contains(extraTag));
            }
            if(term!="")
            {
                if(hits==null || term!=hitTerm)SetHits(term,MatchFields(catalog,trash,term,default));
                items=items.Where(p=>hits!.ContainsKey(p.Id)).Select(p=>p with {HitField=hits![p.Id]});
                if(order==LibrarySort.Default)items=items.OrderBy(p=>p.HitField switch{"DOI"=>0,"题名"=>1,"作者"=>2,_=>3});
            }
            items=(filter=="trash"?LibrarySort.Default:order) switch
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
            normalPaperTemplate??=Local.ItemTemplate;
            bool inTrash=filter=="trash";
            Local.ItemTemplate=inTrash?(DataTemplate)Local.FindResource("UnifiedTrashTemplate"):normalPaperTemplate;
            PaperColumns.Visibility=Show(!inTrash);
            Local.SelectionMode=inTrash?SelectionMode.Single:SelectionMode.Extended;
            object[] combined=inTrash
                ? visible.Where(_=>TrashTypeFilter.SelectedIndex!=2).Select(p=>(Row:(object)Row(p),Deleted:p.Deleted??0))
                    .Concat(trashedPresentations.Where(_=>TrashTypeFilter.SelectedIndex!=1)
                        .Select(p=>(Row:(object)new PresentationTrashLine(p),Deleted:p.DeletedAt??0)))
                    .OrderByDescending(x=>x.Deleted).Select(x=>x.Row).ToArray()
                : visible.Select(p=>(object)Row(p)).ToArray();
            static string Id(object row)=>row switch{PaperLine p=>p.Paper.Id,PresentationTrashLine p=>p.File.Id,_=>""};
            resultPages=Math.Max(1,(combined.Length+49)/50);
            if(explicitSelection!=null)
            {
                int n=Array.FindIndex(combined,x=>Id(x)==explicitSelection);
                if(n>=0)resultIndex=n/50;
            }
            resultIndex=Math.Clamp(resultIndex,0,resultPages-1);
            PageControls.Visibility=Show(resultPages>1);
            ResultPage.Text=$"{resultIndex+1} / {resultPages}";
            var rows=combined.Skip(resultIndex*50).Take(50).ToArray();
            Local.ItemsSource=rows;
            Local.SelectedItem=rows.FirstOrDefault(p=>Id(p)==select)??rows.FirstOrDefault();
            CountLabel.Text=combined.Length+(inTrash?" 项":" 篇");
            EmptyLibrary.Visibility=Show(rows.Length==0);
            EmptyMessage.Text=filter!="trash" && (term!="" || stateFilter!=null)?"没有匹配的文献":filter=="trash"?"此筛选下没有已删除资料":"这里还没有文献";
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
        if(choice=="trash" && LibraryBrowserVisible)CloseLibraryBrowser();
        if(!LibraryBrowserVisible)vm.Reset();vm.Scope=project;
        filter=choice;tag=label;stateFilter=null;
        resultIndex=0;
        if(choice=="trash"){rendering=true;try{TrashTypeFilter.SelectedIndex=0;}finally{rendering=false;}}
        ClearRefinements();
        singleNav=singleDetail=false;
        LibraryQuery="";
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
    private void NewProjectClick(object s,RoutedEventArgs e)=>Run(()=>ProjectDialogAsync(null));
    private int queryVersion;
    private string libraryQuery="";
    private string LibraryQuery {get=>libraryQuery;set{if(InTrash)value="";if(libraryQuery==value)return;libraryQuery=value;LibraryQueryChanged();}}
    private void LibraryQueryChanged()=>Run(async ()=>{
        int seq=++queryVersion;
        resultIndex=0;
        queryCancel?.Cancel();
        using var cancel=new CancellationTokenSource();
        queryCancel=cancel;
        string term=LibraryQuery.Trim();
        ActiveLibraryQuery.Text=term==""?"":"筛选："+term;
        ActiveLibraryQuery.ToolTip=term;
        ActiveLibraryQuery.Visibility=ResetSearch.Visibility=Show(term!="");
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
    private void ClearQuery(object s,RoutedEventArgs e)=>LibraryQuery="";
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
        if(!InTrash && e.Key==Key.Delete && SelectedPaper?.Deleted==null)Run(ChangeTrashAsync);
    }
    private void OpenLocal(object s,RoutedEventArgs e)
    {
        if(SelectedTrashedPresentation!=null){ShowDetails(s,e);return;}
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
    private void AttachSelected(object s,RoutedEventArgs e)=>Run(()=>AttachPaperAsync(Inspected));
    private async Task AttachPaperAsync(PaperView? p)
    {
        if(p==null || p.Deleted!=null){vm.Message="请选择资料库中的论文。";return;}
        RequireReader();
        var choice=AttachmentChoice.Capture(p,vm.Scope is {} scope && p.Projects.Contains(scope.Id)?scope.Id:null,vm.Origin?.ContextId);
        var dialog=new OpenFileDialog {Filter="PDF 或 CAJ|*.pdf;*.caj|所有文件|*.*",Title="补充全文 · "+p.Title};
        if(dialog.ShowDialog(this)!=true)return;
        await TransferAsync(library.Import(dialog.FileName),Site.Local,choice:choice);
    }
    private async Task ChangeTrashAsync()
    {
        if(SelectedTrashedPresentation is {} ppt)
        {
            await library.TrashPresentationAsync(ppt.Id,false);
            await ReloadCatalogAsync();
            if(presentationWindow!=null)await presentationWindow.RefreshLibraryAsync();
            vm.Message="PPT 已恢复到原分类。";
            return;
        }
        if(Inspected is not {} p)return;
        bool deleting=p.Deleted==null;
        if(deleting && reader.EditorPaperId==p.Id){ShowEditingMark();return;}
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
        if(InTrash)return;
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
    private void ExportClick(object s,RoutedEventArgs e)=>Run(ExportSelectionAsync);
    private void TrashClick(object s,RoutedEventArgs e)=>Run(ChangeTrashAsync);
    private void PurgeClick(object s,RoutedEventArgs e)=>Run(async ()=>{
        if(SelectedTrashedPresentation is {DeletedAt:long deletedAt} ppt)
        {
            if(MessageBox.Show(this,$"永久删除「{ppt.Title}」及其受管副本？此操作不可撤销，库外原文件不受影响。",
                "永久删除 PPT",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            int pending=await library.PurgePresentationAsync(ppt.Id,deletedAt);
            await ReloadCatalogAsync();
            if(presentationWindow!=null)await presentationWindow.RefreshLibraryAsync();
            vm.Message=pending==0?"已永久删除所选 PPT。":"PPT 条目已删除；受管副本待清理，可在任务中心重试。";
        }
        else if(Inspected is {Deleted:not null} p)await PurgeSelectedAsync(p);
    });
    private void CleanupClick(object s,RoutedEventArgs e)=>Run(async ()=>{
        if(pane!=4 || !TaskCleanup.IsEnabled)return;
        TaskCleanup.IsEnabled=false;
        try {vm.Message=$"待清理文件 {await library.CleanupAsync()} 份。";TaskCleanupReport.Text=vm.Message;}
        finally{TaskCleanup.IsEnabled=true;}
    });
    private void UpdateDirectActions()
    {
        var p=Inspected;
        bool active=p is {Deleted:null},deleted=p is {Deleted:not null};
        bool inTrash=InTrash;
        ActiveLibraryActions.Visibility=Show(!inTrash);
        TrashActions.Visibility=Show(inTrash);
        LibraryOrganize.Visibility=LibraryExport.Visibility=LibraryTrash.Visibility=Show(active);
        LibraryOrganize.Content=Local.SelectedItems.Count>1?"批量分类":"编辑文献信息";
        LibraryOrganize.IsEnabled=active && !inTrash;
        LibraryRestore.IsEnabled=LibraryPurge.IsEnabled=inTrash && (deleted || SelectedTrashedPresentation!=null);
        PaperHeader.Text=inTrash?"资料类型、名称与删除时间":"题名与来源    ·    拖入 PDF";
        PaperHeader.ToolTip=inTrash?null:"拖入 PDF 后先核对信息与课题，再确认导入。拖动已入库论文到左侧课题可调整分类。";
        CompactDetails.Visibility=Show(!LibraryBrowserVisible && (!Inspector.IsVisible || ActualWidth<960));
        NoteTab.Visibility=InspectorBrowser.Visibility=Show(pane==1 && !inTrash);
        UpdateSearchContext();
    }
}
