using Microsoft.Win32;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private const string BrowserTransfer="browser-file";
    private string? PickPdfPath()
    {
        var picker=new SaveFileDialog
        {
            Title="另存 PDF 副本 · 请选择文献库外的新文件",Filter="PDF 文件|*.pdf",
            DefaultExt=".pdf",AddExtension=true,FileName="论文.pdf",OverwritePrompt=false
        };
        while(picker.ShowDialog(this)==true)
        {
            if(!File.Exists(picker.FileName))return picker.FileName;
            Notice.Inform(this,"目标文件已存在，请选择其他名称。","保留原文件");
        }
        return null;
    }

    private void DownloadPdfClick(object s,RoutedEventArgs e)=>Run(async ()=>
    {
        if(Browser is not {} browser || browser.Result!="已打开" || browser.IsDownloading)
        {vm.Message="请先打开单篇 PDF，或在原站点击下载。";return;}
        await browser.SaveCurrentPdfAsync();
    });
    private void SaveCopyClick(object s,RoutedEventArgs e)=>Run(async ()=>
    {
        if(ChosenJob is not {State:Stage.Complete or Stage.Pending} job || PickPdfPath() is not {} path)return;
        await library.SavePdfCopyAsync(job.Id,path);
        vm.Message="PDF 已另存，文献库内的文件保持不变。";
    });

    private async Task OfferBrowserPdfAsync(SiteBrowser browser,string host,DeliverFile receive)
    {
        if(exiting || protection!=null || loadingPreview || running.ContainsKey(BrowserTransfer) ||
            !BrowserContext || Browser!=browser || !browser.View.IsVisible || OwnedWindows.Count!=0)
        {vm.Message="下载未开始，请先回到原站页面并完成当前操作。";return;}
        RequireReader();
        string address=browser.Address;
        var project=FindProject(vm.ProjectId);
        var context=vm.Origin?.ContextId;
        var dialog=new LibraryDialog(this,"下载论文 PDF",
            $"文件来源　{host}\n默认保存到文献库。核对首页后选择已有论文或新建题录。仅接收有权下载的 PDF。",
            "下载并核对","下载并另存一份…");
        dialog.Height=352;
        dialog.Choose("归档范围",project==null?["全部文献"]:[project.Path,"全部文献"]);
        if(dialog.ShowDialog()!=true){vm.Message="已取消下载。";return;}
        string? path=dialog.AlternateChosen?PickPdfPath():null;
        if(dialog.AlternateChosen && path==null){vm.Message="已取消下载。";return;}
        if(exiting || !BrowserContext || Browser!=browser || browser.Address!=address || protection!=null)
        {vm.Message="页面已改变，请重新确认下载。";return;}
        var intent=new Intent(Keys.New(),null,BrowserNavigation.Source(host),context,
            ReceivingProjectId:dialog.Choice.SelectedIndex==0?project?.Id:null);
        using var cancel=new CancellationTokenSource();
        running.Add(BrowserTransfer,cancel);
        Transfer job;
        try
        {
            vm.Message="正在下载并校验 PDF · "+host;
            var work=library.AcceptAsync(intent,receive,validator.InspectAsync,cancel.Token);
            while(!work.IsCompleted)
            {
                await Task.WhenAny(work,Task.Delay(400));
                if(!work.IsCompleted)await vm.RefreshJobsAsync();
            }
            job=await work;
            await vm.RefreshJobsAsync();
            if(job.State!=Stage.Pending)
            {
                vm.Message=job.Error==Failure.InvalidPdf?"当前内容不是可保存的 PDF。请在原站点击 PDF 下载。":
                    WorkspaceModel.Explain(job.Error??Failure.WriteFailed);
                return;
            }
            if(path!=null && !exiting)
            {
                try {await library.SavePdfCopyAsync(job.Id,path,cancel.Token);}
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or WorkbenchException)
                {
                    Notice.Inform(this,"自选位置写入失败。校验过的 PDF 已保留，请完成归档后到任务中心重新另存。","未写入副本",NoticeKind.Warning);
                }
            }
        }
        finally {running.Remove(BrowserTransfer);}
        if(exiting)return;
        vm.Message="PDF 已下载，等待核对归属。";
        if(BrowserContext && Browser==browser && vm.Origin?.ContextId==context && !loadingPreview)
        {
            ShowPending(job.Id);
            await ReviewPendingAsync(job);
        }
        else vm.Message="PDF 已保留，请在任务中心核对首页与归属。";
    }
}
