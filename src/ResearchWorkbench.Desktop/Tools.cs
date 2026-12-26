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
        public string Filename=>(Path.StartsWith("paste:")?"粘贴引文":System.IO.Path.GetFileName(Path))+(Entry>0?$"    ·    第 {Entry} 条":"");
        public bool Pdf=>Path.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase);
        public string Info=>string.Join("  ·  ",new[]{Pdf?"PDF 正文":"仅题录",Fields.Authors,Fields.Year?.ToString(),Fields.Venue,Fields.Doi}
            .Where(x=>!string.IsNullOrWhiteSpace(x)));
        public bool Include {get;set;}=Available;
        public string Color=>Status.StartsWith("已")?"#219575":Available?"#4285C9":"#BF7A28";
    }
    private readonly ObservableCollection<Candidate> batch=[];
    private Candidate? revising;
    private bool batchBusy;
    private string? batchScope;
    private CancellationTokenSource? importing;
    private void BatchClick(object s,RoutedEventArgs e)
    {
        if(InTrash || saving)return;
        if(pane!=3)revising=null;
        if(batchBusy && batchScope!=vm.ProjectId){vm.Message="正在导入其他课题，请等待当前操作完成。";return;}
        if(batchScope!=vm.ProjectId)batch.Clear();
        if(batch.Count==0 || batchScope!=vm.ProjectId)
            batchProjectIds=vm.ProjectId is {} project?[project]:[];
        batchScope=vm.ProjectId;
        UpdateBatchProjects();
        BatchList.ItemsSource=batch;
        Navigate(6);
        BatchHint();
    }
    private void BatchHint()
    {
        if(pane!=6)return;
        int done=batch.Count(c=>c.Status.StartsWith("已"));
        ToolHint.Text=batch.Count==0?"可拖入 PDF、BibTeX 或 RIS 文件，也可粘贴多条引文。":
            $"共 {batch.Count} 项    已导入 {done} 项    可导入 {batch.Count(c=>c.Available)} 项    核对信息和课题后确认";
        ImportButton.IsEnabled=!batchBusy && batch.Any(c=>c.Available);
        BatchChooseProjects.IsEnabled=!batchBusy;
    }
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
    }
    private void DropFiles(object sender,DragEventArgs e)
    {
        DragFiles(sender,e);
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
                batch.Add(new(path,new("第 "+(i+1)+" 条"),"无法导入",entry.Error,false,i+1));
                continue;
            }
            string doi=Terms.Doi(fields.Doi);
            bool similar=!known.Add(Terms.Key(fields.Title)) || doi!="" && dois.Contains(doi);
            dois.Add(doi);
            bool invalid=entry.Error!="";
            batch.Add(new(path,fields,invalid?"待校对":similar?"疑似重复":"可导入",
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
        if(item.PaperId!=null){await AttachBatchAsync(item,item.PaperId,null,token);return;}
        if(item.Path.StartsWith("paste:")){vm.Message="请修正引文后重新粘贴。";return;}
        int index=batch.IndexOf(item);
        batch.RemoveAt(index);
        try
        {
            if(item.Entry>0)
            {
                if(new FileInfo(item.Path).Length>2_000_000)throw new WorkbenchException(Failure.TooLarge);
                await PreviewCitationsAsync(item.Path,await File.ReadAllTextAsync(item.Path,token),token,item.Entry);
            }
            else await PreviewFilesAsync([item.Path],token);
        }
        catch {batch.Insert(index,item);throw;}
    }
    private void ClearBatch(object sender,RoutedEventArgs e)
    {
        if(batchBusy || saving)return;
        batch.Clear();
        revising=null;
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
                batch.Add(new(path,fields,untitled?"待校对":similar?"疑似重复":"可导入",
                    untitled?"文件中没有有效题名，请校对后保存。":similar?"请校对后选择复用或独立保留，已有笔记不会被覆盖。":
                    $"来源文件   {info.Name}     {fields.Authors}   {fields.Year}   {fields.Doi}",!similar && !untitled,ExpectedHash:expectedHash));
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or WorkbenchException or TimeoutException)
            {
                batch.Add(new(path,new(info.Name),"无法导入",WorkspaceModel.Explain(ex is WorkbenchException error?error.Code:Failure.InvalidInput)));
            }
        }
        BatchList.SelectedItem=batch.FirstOrDefault();
    }
    private void ReviseItem(object s,RoutedEventArgs e)
    {
        if(batchBusy || saving)return;
        if(BatchList.SelectedItem is not Candidate {Status:"待校对" or "疑似重复" or "可导入"} row)
        {vm.Message="请选择可导入或待校对的题录。";return;}
        revising=row;
        Edit(row.Fields,projectIds:batchProjectIds);
    }
    private async Task FinishRevisedAsync(Candidate item,string id,string? project)
    {
        if(ReferenceEquals(revising,item))revising=null;
        await AttachBatchAsync(item,id,project,default,explicitReview:true);
        await ReloadCatalogAsync(id);
        await vm.RefreshJobsAsync();
    }
    private void Replace(Candidate old,string status,string summary,string? savedId=null,Citation? fields=null)
    {
        int index=batch.IndexOf(old);
        if(index<0)return;
        batch[index]=new(old.Path,fields??old.Fields,status,summary,false,old.Entry,savedId,old.ExpectedHash);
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
            Terms.Key(item.Fields.Title)!=Terms.Key(p.Title))
            job=await library.ConfirmAsync(Keys.New(),job.Id,target,validator.InspectAsync,token);
        Replace(item,job.State==Stage.Complete?"已导入":job.State==Stage.Pending?"待确认":"仅存题录",
            job.State==Stage.Complete?"PDF 已校验并保存。":"题录已保留，请在任务中心核对。"+WorkspaceModel.Explain(job.Error??Failure.WriteFailed),id,p.Fields);
    }
    private void CommitBatch(object s,RoutedEventArgs e)=>Run(()=>BatchWorkAsync(CommitFilesAsync));
    private async Task CommitFilesAsync(CancellationToken token)
    {
        string[] projects=batchProjectIds.ToArray();
        string? project=projects.FirstOrDefault();
        foreach(var item in batch.Where(c=>c.Include && c.Available).ToArray())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var saved=await library.SaveAsync(new(Keys.New(),item.Fields,project,ProjectIds:projects));
                if(saved.PaperId==null)Replace(item,"疑似重复","已有相似题录，请校对后选择复用或独立保留。");
                else await AttachBatchAsync(item,saved.PaperId,project,token);
            }
            catch(Exception ex)when(ex is WorkbenchException or IOException or UnauthorizedAccessException or TimeoutException)
            {
                Replace(item,"待校对",WorkspaceModel.Explain(ex is WorkbenchException w?w.Code:Failure.WriteFailed));
            }
        }
        vm.Message="处理完成，可在文献库查看结果。";
    }
}
