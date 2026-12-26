using System.Windows.Controls;
using Microsoft.Win32;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private Transfer? pendingForEdit;
    private bool loadingPreview;

    private void TaskChanged(object sender,SelectionChangedEventArgs e)=>UpdateTaskActions();
    private void UpdateTaskActions()
    {
        if(TaskHint==null)return;
        var job=ChosenJob;
        ClearTask.IsEnabled=!clearingTasks && CanClearTask(job);
        ClearTasks.IsEnabled=!clearingTasks && vm.Transfers.Any(CanClearTask);
        ReviewPending.IsEnabled=!loadingPreview && job?.State==Stage.Pending;
        SaveCopy.IsEnabled=job?.State is Stage.Complete or Stage.Pending;
        RetryLocal.IsEnabled=job?.State is Stage.Failed or Stage.Cancelled;
        TaskHint.Text=job?.State switch
        {
            Stage.Pending=>"文件尚未归档。核对 PDF 首页并选择正确的论文，取消会保留待确认任务。",
            Stage.Failed or Stage.Cancelled=>"可选择已有的本地 PDF 重试，不会重新发起网站请求。",
            Stage.Complete=>"文件已归档。可定位到所属论文。",
            null=>"请选择一个文件任务。",
            _=>"正在处理文件，请等待校验和归档完成。"
        };
    }

    private void ShowPending(string jobId)
    {
        if(pane!=4)Navigate(4);
        TaskFilter.SelectedIndex=2;
        RenderJobs();
        TaskList.SelectedItem=TaskList.Items.Cast<JobLine>().FirstOrDefault(row=>row.Job.Id==jobId);
        if(TaskList.SelectedItem!=null)TaskList.ScrollIntoView(TaskList.SelectedItem);
    }

    private ProjectRef? FindProject(string? id)=>vm.Projects.FirstOrDefault(p=>p.Id==id);

    private string? CurrentArxivAddress=>Browser is { Result:"已打开", Source:not Site.Fixture } page &&
        policy.CanReceiveArxiv(page.Address)?page.Address:null;
    private void UpdateArxivButton()
    {
        SaveArxiv.Visibility=Show(CurrentArxivAddress!=null);
        DownloadPdf.Visibility=Show(Browser!=null && Provider!=Site.Fixture && CurrentArxivAddress==null);
    }
    private void ArxivClick(object s,RoutedEventArgs e)=>Run(ReceiveArxivAsync);
    private async Task ReceiveArxivAsync()
    {
        RequireReader();
        var page=Browser;
        if(!BrowserContext || CurrentArxivAddress is not {} address)throw new WorkbenchException(Failure.PolicyDenied);
        var dialog=new AttachmentDialog(this,catalog,FindProject(vm.ProjectId),vm.Origin?.ContextId,null,
            "确认接收这一篇",address+"\n仅接收上方公开 PDF，不携带登录信息。请选择归属论文。");
        dialog.Title="保存 arXiv 公开 PDF";
        if(dialog.ShowDialog()!=true)return;
        if(!BrowserContext || page!=Browser || CurrentArxivAddress!=address)
        {
            vm.Message="网页已改变，请重新核对地址。未发起接收。";
            return;
        }
        if(dialog.CreateNew){CollectClick(this,new());return;}
        if(dialog.Choice is not {} choice)return;
        await TransferAsync(library.OpenLink(new(address),Site.OpenPdf,client),Site.OpenPdf,choice:choice);
    }

    private async Task ChooseLocalAttachmentAsync(Transfer? retry)
    {
        RequireReader();
        var project=FindProject(retry==null?vm.ProjectId:retry.ProjectId);
        var dialog=new AttachmentDialog(this,catalog,project,vm.Origin?.ContextId,retry==null?vm.Selected?.Id:retry.PaperId,
            "选择本地 PDF","先核对论文和课题，再选择已获准保存的文件。原件不会移动或删除。");
        if(dialog.ShowDialog()!=true)return;
        if(dialog.CreateNew){CollectClick(this,new());return;}
        if(dialog.Choice is not {} choice)return;
        var picker=new OpenFileDialog {Filter="PDF 文件|*.pdf|所有文件|*.*",Title="补充全文 · "+choice.Title};
        if(picker.ShowDialog(this)==true)
            await TransferAsync(library.Import(picker.FileName),Site.Local,retry:retry,choice:choice);
    }

    private async Task<(AttachmentDialog Dialog,string Title)> PendingDialogAsync(Transfer job,string? preferred)
    {
        var data=await library.ReadPendingAsync(job.Id);
        byte[]? preview=null;
        var pdf=await validator.OpenAsync(data,new(),captureFirstPage:bytes=>preview=bytes);
        string title=string.Join(" ",pdf.Title.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
        var dialog=new AttachmentDialog(this,catalog,FindProject(job.ProjectId),vm.Origin?.ContextId,preferred,
            "确认归档","以首页为准选择论文。文件中的题名可能不准确，确认后不会改写已有题录。",
            preview??throw new WorkbenchException(Failure.InvalidPdf),
            $"共 {pdf.Pages} 页   ·   {job.Bytes/1024d:N0} KB\n"+(title==""?"文件未提供题名":title),title);
        dialog.NewCitation.Content="新建题录…";
        return (dialog,title);
    }

    private async Task ReviewPendingAsync(Transfer job,string? preferred=null)
    {
        RequireReader();
        if(loadingPreview)return;
        loadingPreview=true;
        ReviewPending.IsEnabled=false;
        TaskHint.Text="正在核对文件并生成首页预览…";
        try
        {
            var (dialog,title)=await PendingDialogAsync(job,preferred);
            if(pane!=4 || ChosenJob?.Id!=job.Id || exiting)return;
            if(dialog.ShowDialog()!=true){vm.Message="文件仍在待确认列表，未改变归属。";return;}
            if(dialog.CreateNew)
            {
                Edit(new(title,Source:job.Source),pending:job);
                vm.Message="请校对题录与课题。保存后还需确认 PDF 归属。";
                return;
            }
            if(dialog.Choice is {} choice)await ConfirmFileAsync(job,choice);
        }
        finally {loadingPreview=false;UpdateTaskActions();}
    }

    private Task<Transfer?> ConfirmFileAsync(Transfer job,AttachmentChoice choice)=>
        TransferAsync((_,_)=>Task.CompletedTask,job.Source,job,choice:choice);
}
