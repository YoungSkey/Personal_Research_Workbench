using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Windows.Controls;
using Microsoft.Win32;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private sealed record JobLine(Transfer Job,string Summary)
    {
        public string State=>WorkspaceModel.State(Job.State);
        public bool Active=>Job.State is Stage.Queued or Stage.Receiving or Stage.Validating or Stage.Committing;
        public string Color=>Job.State==Stage.Complete?"#219575":Active?"#458ED8":"#CA8030";
    }
    private bool clearingTasks;
    private static bool CanClearTask(Transfer? job)=>job?.State is Stage.Complete or Stage.Failed or Stage.Cancelled;
    private void ClearTaskClick(object s,RoutedEventArgs e)=>Run(()=>ClearTaskRecordsAsync(false));
    private void ClearTasksClick(object s,RoutedEventArgs e)=>Run(()=>ClearTaskRecordsAsync(true));
    private async Task ClearTaskRecordsAsync(bool all)
    {
        if(clearingTasks || pane!=4)return;
        var selected=ChosenJob;
        if(!all && !CanClearTask(selected))return;
        if(all && !vm.Transfers.Any(CanClearTask))return;
        clearingTasks=true;UpdateTaskActions();
        try
        {
            var count=await library.ClearTaskHistoryAsync(all?null:selected!.Id);
            await vm.RefreshJobsAsync();
            if(pane==4)vm.Message=$"已清除 {count} 条结束任务记录，文献与附件不受影响。";
        }
        finally{clearingTasks=false;UpdateTaskActions();}
    }
    private void FilterJobs(object s,SelectionChangedEventArgs e)=>RenderJobs();
    private void RenderJobs()
    {
        if(TaskList==null)return;
        string? selected=ChosenJob?.Id;
        var rows=vm.Transfers.Select(j=>new JobLine(j,vm.ProjectName(j.ProjectId)+"   /   "+WorkspaceModel.Label(j.Source)+"   ·   "+
            (j.State==Stage.Pending && j.PaperId==null?"已下载，待核对归属":j.Error!=null?WorkspaceModel.Explain(j.Error.Value):j.Reused?"已复用本地文件":$"{j.Bytes:N0} 字节")))
            .Where(row=>TaskFilter.SelectedIndex switch{
                1=>row.Active,2=>row.Job.State==Stage.Pending,3=>row.Job.State is Stage.Failed or Stage.Cancelled,
                4=>row.Job.State==Stage.Complete,_=>true
            }).ToArray();
        TaskList.ItemsSource=rows;
        TaskList.SelectedItem=rows.FirstOrDefault(j=>j.Job.Id==selected)??rows.FirstOrDefault();
        UpdateTaskActions();
        if(pane==4 && rows.Length==0)ToolHint.Text="当前没有符合条件的任务";
    }

    private sealed record Candidate(string Path,Citation Fields,string Status,string Detail,bool Available=false,int Entry=0,string? PaperId=null,string? ExpectedHash=null)
    {
        public string Title=>Fields.Title;
        public string Filename=>(Path.StartsWith("manual:")?"手动收录":Path.StartsWith("paste:")?"粘贴引文":System.IO.Path.GetFileName(Path))+(Entry>0?$"    ·    第 {Entry} 条":"");
        public string QueueId {get;init;}=Keys.New();
        public string[] Projects {get;init;}=[];
        public string ProjectSummary {get;init;}="未分类文献";
        public string Tags=>string.Join("、",System.Text.RegularExpressions.Regex.Matches(Fields.Note,@"(?<!\S)#([\p{L}\p{N}_-]{1,32})").Select(m=>m.Groups[1].Value).Distinct());
        public string? OriginalTitle {get;init;}
        public bool Reviewed {get;init;}
        public bool NeedsTitleReview {get;init;}
        public PaperView? Reuse {get;init;}
        public bool Separate {get;init;}
        public bool CanEdit=>PaperId==null && Status is "待校对" or "疑似重复" or "可导入" or "已核对";
        public bool Pdf=>Path.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase);
        public string Info=>string.Join("  ·  ",new[]{Pdf?"PDF 正文":"仅题录",Fields.Authors,Fields.Year?.ToString(),Fields.Venue,Fields.Doi}
            .Where(x=>!string.IsNullOrWhiteSpace(x)));
        public bool Include {get;set;}=Available;
        public string Color=>Status.StartsWith("已")?"#219575":Available?"#4285C9":"#BF7A28";
    }
    private readonly ObservableCollection<Candidate> batch=[];
    private Candidate? revising;
    private bool batchManual;
    private bool batchBusy;
    private string? batchScope;
    private CancellationTokenSource? importing;
    private void BatchClick(object s,RoutedEventArgs e)
    {
        if(InTrash || saving)return;
        if(pane!=3){revising=null;batchManual=false;}
        if(batchBusy){vm.Message="正在处理导入项目，请等待当前操作完成。";return;}
        var scope=pane==0?vm.Scope?.Id:vm.ProjectId;
        if(batch.Count==0 || batchScope!=scope)
            batchProjectIds=scope is {} project?[project]:[];
        batchScope=scope;
        UpdateBatchProjects();
        BatchList.ItemsSource=batch;
        Navigate(6);
        BatchHint();
    }
    private void BatchHint()
    {
        if(pane!=6)return;
        int done=batch.Count(c=>c.PaperId!=null);
        ToolHint.Text=batch.Count==0?"可拖入 PDF、BibTeX 或 RIS 文件，也可粘贴多条引文。":
            $"共 {batch.Count} 项    已写入题录 {done} 项    已勾选 {batch.Count(c=>c.Available && c.Include)} 项    核对信息和课题后确认";
        ImportButton.IsEnabled=!batchBusy && batch.Any(c=>c.Available && c.Include);
        BatchChooseProjects.IsEnabled=ImportButton.IsEnabled;
    }
    private void BatchSizeChanged(object s,SizeChangedEventArgs e)
    {
        if(BatchProjectHeader==null || BatchStatusHeader==null)return;
        double width=e.NewSize.Width;
        double projects=width>=800?190:width>=580?132:86;
        BatchProjectHeader.Tag=projects;BatchProjectHeader.Width=projects+24;
        BatchStatusHeader.Width=width>=580?105:64;
    }
    private void BatchChecked(object s,RoutedEventArgs e)=>Dispatcher.BeginInvoke(new Action(BatchHint));
    private void PickFiles(object s,RoutedEventArgs e)=>Run(async ()=>{
        if(batchBusy || saving)return;
        var dialog=new OpenFileDialog{Multiselect=true,Title="选择待导入的文件",Filter="文献和引文|*.pdf;*.bib;*.bibtex;*.ris"};
        if(dialog.ShowDialog(this)==true)await BatchWorkAsync(ct=>PreviewFilesAsync(dialog.FileNames,ct));
    });
    private void DragFiles(object sender,DragEventArgs e)
    {
        e.Handled=true;
        e.Effects=!batchBusy && (e.AllowedEffects & DragDropEffects.Copy)!=0 && e.Data.GetDataPresent(DataFormats.FileDrop,false)
            ?DragDropEffects.Copy:DragDropEffects.None;
        SetImportDropZoneState(true,e.Effects==DragDropEffects.Copy);
        UpdatePdfDragVisual(e,e.Effects==DragDropEffects.Copy,"松开后进入导入预览");
    }
    private void DragFilesEnter(object sender,DragEventArgs e)=>DragFiles(sender,e);
    private void DragFilesLeave(object sender,DragEventArgs e)
    {
        SetImportDropZoneState(false,true);
        HidePdfDragVisual();
    }
    private void DropFiles(object sender,DragEventArgs e)
    {
        DragFiles(sender,e);
        SetImportDropZoneState(false,true);
        HidePdfDragVisual();
        if(e.Effects==DragDropEffects.Copy)Run(()=>PreviewDropAsync(e.Data));
    }
    private Task PreviewDropAsync(IDataObject data)
    {
        if(!batchBusy && data.GetData(DataFormats.FileDrop,false) is string[] files)
            return BatchWorkAsync(ct=>PreviewFilesAsync(files,ct));
        return Task.CompletedTask;
    }
    private void PasteCitations(object sender,RoutedEventArgs e)=>Run(()=>PreviewPasteAsync(Clipboard.GetDataObject()));
    private async Task PreviewPasteAsync(IDataObject? data)
    {
        if(batchBusy || saving)return;
        string? text=data?.GetData(DataFormats.UnicodeText) as string;
        if(string.IsNullOrWhiteSpace(text)){vm.Message="剪贴板没有可读的引文。";return;}
        await BatchWorkAsync(ct=>PreviewCitationsAsync("paste:"+Keys.New(),text,ct));
    }
    private async Task PreviewCitationsAsync(string path,string text,CancellationToken token,int? only=null)
    {
        var entries=await Task.Run(()=>library.ParseEntries(text,Site.Local),token);
        var known=new HashSet<string>(catalog.Select(p=>Terms.Key(p.Title)));
        var dois=new HashSet<string>(catalog.Select(p=>Terms.Doi(p.Fields.Doi)));
        foreach(var old in batch){known.Add(Terms.Key(old.Title));dois.Add(Terms.Doi(old.Fields.Doi));}
        if(only>entries.Length)throw new WorkbenchException(Failure.InvalidInput);
        for(int i=0;i<entries.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            if(only!=null && i+1!=only)continue;
            var entry=entries[i];
            if(entry.Fields is not {} fields)
            {
                AddCandidate(new(path,new("第 "+(i+1)+" 条"),"无法导入",entry.Error,false,i+1));
                continue;
            }
            string doi=Terms.Doi(fields.Doi);
            bool similar=!known.Add(Terms.Key(fields.Title)) || doi!="" && dois.Contains(doi);
            dois.Add(doi);
            bool invalid=entry.Error!="";
            AddCandidate(new(path,fields,invalid?"待校对":similar?"疑似重复":"可导入",
                invalid?entry.Error:similar?"请核对后选择复用或单独保留。":
                $"{fields.Authors}   {fields.Year}   {fields.Venue}   {fields.Doi}",!invalid && !similar,i+1));
        }
        BatchList.SelectedItem=batch.LastOrDefault();
    }
    private void RetryItem(object sender,RoutedEventArgs e)=>Run(async ()=>
    {
        if(batchBusy || BatchList.SelectedItem is not Candidate item || item.Status is not ("无法导入" or "仅存题录"))
        {vm.Message="请选中失败的项目。待确认文件请在任务中心处理。";return;}
        await BatchWorkAsync(ct=>RetryItemAsync(item,ct));
    });
    private async Task RetryItemAsync(Candidate item,CancellationToken token)
    {
        if(item.PaperId!=null){await AttachBatchAsync(item,item.PaperId,item.Projects.FirstOrDefault(),token,explicitReview:item.Reviewed);return;}
        if(item.Path.StartsWith("paste:") || item.Path.StartsWith("manual:")){vm.Message="请修正引文后重新粘贴。";return;}
        int index=batch.IndexOf(item);
        batch.RemoveAt(index);
        int remaining=batch.Count;
        try
        {
            if(item.Entry>0)
            {
                if(new FileInfo(item.Path).Length>2_000_000)throw new WorkbenchException(Failure.TooLarge);
                await PreviewCitationsAsync(item.Path,await File.ReadAllTextAsync(item.Path,token),token,item.Entry);
            }
            else await PreviewFilesAsync([item.Path],token);
            for(int i=remaining;i<batch.Count;i++)batch[i]=WithProjects(batch[i],item.Projects);
        }
        catch {batch.Insert(index,item);throw;}
    }
    private void ClearBatch(object sender,RoutedEventArgs e)
    {
        if(batchBusy || saving)return;
        batch.Clear();
        revising=null;batchManual=false;
        BatchHint();
    }
    private void StopBatch(object s,RoutedEventArgs e)=>importing?.Cancel();
    private async Task BatchWorkAsync(Func<CancellationToken,Task> work)
    {
        if(batchBusy || saving)return;
        batchBusy=true;
        using var cancel=new CancellationTokenSource();
        importing=cancel;
        StopImport.Visibility=Visibility.Visible;
        BatchList.IsEnabled=ImportButton.IsEnabled=BatchChooseProjects.IsEnabled=false;
        try { await work(cancel.Token); }
        catch(OperationCanceledException)when(cancel.IsCancellationRequested){vm.Message="已停止导入，已保存的项目仍保留。";}
        finally
        {
            batchBusy=false;
            StopImport.Visibility=Visibility.Collapsed;
            BatchList.IsEnabled=true;
            importing=null;
            await ReloadCatalogAsync();
            await vm.RefreshJobsAsync();
            BatchHint();
        }
    }
    private async Task PreviewFilesAsync(string[] files,CancellationToken token,bool direct=false)
    {
        foreach(string path in files)
        {
            token.ThrowIfCancellationRequested();
            if(batch.Any(c=>string.Equals(c.Path,path,StringComparison.OrdinalIgnoreCase)))continue;
            var info=new FileInfo(path);
            try
            {
                Citation fields;
                bool untitled=false;
                string? expectedHash=null;
                if(info.Extension.Equals(".pdf",StringComparison.OrdinalIgnoreCase))
                {
                    RequireReader();
                    if(info.Length>128L*1024*1024)throw new WorkbenchException(Failure.TooLarge);
                    var bytes=await File.ReadAllBytesAsync(path,token);
                    expectedHash=Convert.ToHexString(SHA256.HashData(bytes));
                    var check=await validator.InspectAsync(new(Keys.New(),bytes),token);
                    untitled=!Terms.CanSearch(check.Title);
                    fields=new(untitled?Path.GetFileNameWithoutExtension(path):check.Title);
                    if(direct && Terms.CanSearch(fields.Title))untitled=false;
                }
                else
                {
                    if(info.Length>2_000_000)throw new WorkbenchException(Failure.TooLarge);
                    if(info.Extension.ToLowerInvariant() is not (".bib" or ".bibtex" or ".ris"))
                        throw new WorkbenchException(Failure.UnsupportedFormat);
                    await PreviewCitationsAsync(path,await File.ReadAllTextAsync(path,token),token);
                    continue;
                }
                bool similar=catalog.Select(p=>p.Fields).Concat(batch.Select(c=>c.Fields))
                    .Any(c=>Terms.Key(c.Title)==Terms.Key(fields.Title) ||
                        fields.Doi!="" && Terms.Doi(fields.Doi)==Terms.Doi(c.Doi));
                AddCandidate(new(path,fields,untitled?"待校对":similar?"疑似重复":"可导入",
                    untitled?"文件中没有有效题名，请校对后保存。":similar?"请校对后选择复用或独立保留，已有笔记不会被覆盖。":
                    $"来源文件   {info.Name}     {fields.Authors}   {fields.Year}   {fields.Doi}",!similar && !untitled,ExpectedHash:expectedHash){OriginalTitle=fields.Title,NeedsTitleReview=untitled});
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or WorkbenchException or TimeoutException)
            {
                AddCandidate(new(path,new(info.Name),"无法导入",WorkspaceModel.Explain(ex is WorkbenchException error?error.Code:Failure.InvalidInput)));
            }
        }
        BatchList.SelectedItem=batch.FirstOrDefault();
    }
    private void ReviseItem(object s,RoutedEventArgs e)
    {
        if(batchBusy || saving)return;
        if((s as FrameworkElement)?.DataContext is Candidate clicked)BatchList.SelectedItem=clicked;
        if(BatchList.SelectedItem is not Candidate {CanEdit:true} row)
        {vm.Message="请选择可导入或待校对的题录。";return;}
        revising=row;batchManual=false;
        Edit(row.Fields,projectIds:row.Projects);
    }
    private PaperView? PreviewDuplicate(Citation c)
    {
        string key=Terms.Key(c.Title),doi=Terms.Doi(c.Doi);
        return catalog.Where(p=>doi!="" && Terms.Doi(p.Fields.Doi)==doi || Terms.Key(p.Title)==key ||
            key.Length>=8 && Terms.Key(p.Title).Length>=8 && (key.Contains(Terms.Key(p.Title),StringComparison.Ordinal) || Terms.Key(p.Title).Contains(key,StringComparison.Ordinal)))
            .OrderByDescending(p=>doi!="" && Terms.Doi(p.Fields.Doi)==doi).ThenByDescending(p=>Terms.Key(p.Title)==key)
            .ThenByDescending(p=>p.Fields.Year==c.Year).ThenByDescending(p=>p.Fields.Authors==c.Authors).ThenBy(p=>p.Id).FirstOrDefault();
    }
    private async Task StageCitationAsync(bool reuse,bool separate)
    {
        var fields=vm.CitationSnapshot();
        if(vm.CitationProjectIds.Any(id=>!vm.Projects.Any(p=>p.Id==id)))throw new WorkbenchException(Failure.TargetChanged);
        if((reuse || separate) && (comparison!=Draft || duplicate==null)){reuse=separate=false;}
        var prior=revising;
        if(!reuse && !separate && PreviewDuplicate(fields) is {} match)
        {
            duplicate=match;comparison=Draft;ShowDuplicateComparison();return;
        }
        var row=prior??new Candidate("manual:"+Keys.New(),fields,"可导入","手动收录",true);
        var staged=WithProjects(row with {Fields=fields,Status="已核对",Detail="已保存预览设置，确认导入后写入文献库。",Available=true,
            Include=prior==null || !prior.Available || prior.Include,OriginalTitle=row.OriginalTitle??row.Title,Reviewed=true,Reuse=reuse?duplicate:null,Separate=separate},vm.CitationProjectIds);
        await CompleteCitationAsync();
        if(prior==null)batch.Add(staged);else batch[batch.IndexOf(prior)]=staged;
        revising=null;batchManual=false;duplicate=null;
        Navigate(6);BatchList.SelectedItem=staged;BatchHint();
        vm.Message="已保存本项预览设置，尚未导入文献库。";
    }
    private void Replace(Candidate old,string status,string summary,string? savedId=null,Citation? fields=null)
    {
        int index=batch.IndexOf(old);
        if(index<0)return;
        batch[index]=old with {Fields=fields??old.Fields,Status=status,Detail=summary,Available=false,Include=false,PaperId=savedId??old.PaperId};
        BatchList.SelectedIndex=index;
    }
    private async Task AttachBatchAsync(Candidate item,string id,string? project,CancellationToken token,bool explicitReview=false)
    {
        var p=await library.GetAsync(id)??throw new WorkbenchException(Failure.TargetChanged);
        if(!item.Pdf){Replace(item,"已收录","本地题录已保存，可随时补充全文。",id,p.Fields);return;}
        var target=new Target(p.Id,p.Revision,project);
        // The user's reviewed source must be the bytes that reach staging. The normal title,
        // target revision, project and original file protection still apply.
        if(item.ExpectedHash==null)throw new WorkbenchException(Failure.IntegrityFailed);
        var job=await library.AcceptAsync(new(Keys.New(),target,Site.Local),async(path,ct)=>{
            await library.Import(item.Path)(path,ct);
            await using var staged=File.OpenRead(path);
            var hash=Convert.ToHexString(await SHA256.HashDataAsync(staged,ct));
            if(!string.Equals(hash,item.ExpectedHash,StringComparison.Ordinal))
                throw new WorkbenchException(Failure.IntegrityFailed);
        },validator.InspectAsync,token);
        // Explicitly confirming the reviewed file and its corrected title authorizes that
        // exact pair. Reuse the existing confirmation protocol with the ORIGINAL captured
        // target, never a new revision or different paper. Staged hash is rechecked by it.
        if(explicitReview && job.State==Stage.Pending && job.Error==Failure.TargetChanged &&
            (item.NeedsTitleReview || Terms.Key(item.OriginalTitle??item.Fields.Title)!=Terms.Key(p.Title)))
            job=await library.ConfirmAsync(Keys.New(),job.Id,target,validator.InspectAsync,token);
        Replace(item,job.State==Stage.Complete?"已导入":job.State==Stage.Pending?"待确认":"仅存题录",
            job.State==Stage.Complete?"PDF 已校验并保存。":"题录已保留，请在任务中心核对。"+WorkspaceModel.Explain(job.Error??Failure.WriteFailed),id,p.Fields);
    }
    private void CommitBatch(object s,RoutedEventArgs e)=>Run(()=>BatchWorkAsync(CommitFilesAsync));
    private async Task CommitFilesAsync(CancellationToken token)
    {
        foreach(var item in batch.Where(c=>c.Include && c.Available).ToArray())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var projects=item.Projects;
                string? project=projects.FirstOrDefault();
                var saved=await library.SaveAsync(new(Keys.New(),item.Fields,project,item.Reuse?.Id,item.Reuse?.Revision,item.Separate,projects));
                if(saved.PaperId==null)Replace(item,"疑似重复","已有相似题录，请编辑并选择复用或独立保留。");
                else
                {
                    int index=batch.IndexOf(item);
                    var captured=item with {PaperId=saved.PaperId,Status="仅存题录",Available=false,Include=false};
                    batch[index]=captured;
                    try {await AttachBatchAsync(captured,saved.PaperId,project,token,item.Reviewed);}
                    catch(Exception ex)when(ex is WorkbenchException or IOException or UnauthorizedAccessException or TimeoutException)
                    {Replace(captured,"仅存题录",WorkspaceModel.Explain(ex is WorkbenchException w?w.Code:Failure.WriteFailed),saved.PaperId);}
                }
            }
            catch(Exception ex)when(ex is WorkbenchException or IOException or UnauthorizedAccessException or TimeoutException)
            {
                Replace(item,"待校对",WorkspaceModel.Explain(ex is WorkbenchException w?w.Code:Failure.WriteFailed));
            }
        }
        vm.Message="已处理勾选项目；未勾选和待校对项目仍保留在列表。";
    }
}
