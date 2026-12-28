using Microsoft.Win32;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private CancellationTokenSource? protection;
    private RestorePreview? restoredLibrary;

    public async Task ShowLibraryStatusAsync(bool rejected)
    {
        ReaderHelp.Visibility=Show(!ready);
        if(!ready && runtime!=null)Health.Text+="\n"+WorkspaceModel.Explain(Failure.RuntimeMissing);
        RefreshInspector();
        await RefreshDraftCountAsync();
        string file=Path.Combine(library.Paths.Home,"previous-library.txt");
        if(File.Exists(file))
        {
            PreviousLocation.Text="上一个库  "+await File.ReadAllTextAsync(file);
            PreviousLocation.Visibility=ReturnLibrary.Visibility=Visibility.Visible;
        }
        if(rejected)
        {
            Navigate(5);
            vm.Message=ProtectionResult.Text="目标库无法通过复核或正在使用，已保留原库。请检查目录、权限和备份完整性后重新恢复。";
        }
    }

    private string? ChooseFolder(string title)
    {
        var dialog=new OpenFolderDialog{Title=title,Multiselect=false};
        return dialog.ShowDialog(this)==true?dialog.FolderName:null;
    }
    private static string Describe(BackupSummary report)=>
        $"{report.Papers} 篇文献  ·  回收站 {report.Trashed} 篇  ·  {report.Attachments} 个附件（{report.Files-report.Presentations} 份 PDF）  ·  {report.Presentations} 份 PPT（含回收站）\n"+
        $"{report.Notes} 条笔记  ·  {report.Annotations} 条批注  ·  {report.Drafts} 份草稿  ·  {report.Positions} 个阅读位置  ·  资料版本 {report.Revision}";

    private void CancelProtection(object sender,RoutedEventArgs args)
    {
        CancelOperation.IsEnabled=false;
        ProtectionStep.Text="正在取消，请稍候…";
        protection?.Cancel();
    }
    private async Task<bool> ProtectAsync(string step,Func<IProgress<CopyProgress>,CancellationToken,Task> work,bool save=false)
    {
        if(protection!=null || exiting || !started || batchBusy || saving || opening || closingTab || running.Count>0)
        {
            vm.Message="请等待当前导入、接收或保存完成后重试。";
            return false;
        }
        using var cancel=protection=new CancellationTokenSource();
        Body.IsEnabled=TopBar.IsEnabled=false;
        ProtectionStep.Text=step;
        ProtectionProgress.IsIndeterminate=CancelOperation.IsEnabled=true;
        ProtectionBusy.Visibility=Visibility.Visible;
        CancelOperation.Focus();
        var progress=new Progress<CopyProgress>(p=>{
            if(protection!=cancel || cancel.IsCancellationRequested)return;
            ProtectionStep.Text=p.Step+(p.Total>0?$"    {p.Completed} / {p.Total}":"");
            ProtectionProgress.IsIndeterminate=p.Total==0;
            ProtectionProgress.Maximum=Math.Max(1,p.Total);
            ProtectionProgress.Value=p.Completed;
        });
        try
        {
            if(save){await PreserveEditsAsync();await RememberAsync();}
            cancel.Token.ThrowIfCancellationRequested();
            await work(progress,cancel.Token);
            return true;
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested)
        {
            ProtectionResult.Text="已取消，当前资料库和已有备份均保留。";
        }
        catch(Exception ex)
        {
            var code=ex is WorkbenchException w?w.Code:Failure.WriteFailed;
            audit.Record(EventName.Error,code);
            ProtectionResult.Text=code switch
            {
                Failure.SchemaTooNew=>"备份或数据库版本较新，请使用兼容版本。",
                Failure.LibraryModeMismatch=>"样例库与个人库分开保存。请在创建备份的模式下恢复。",
                Failure.UnsafePath=>"目录或清单路径不安全。请选资料库与备份以外的独立目录，避开链接和重复路径。",
                Failure.FileMissing=>"缺少清单、数据库、PDF 或指定目录，请核对文件是否齐全。",
                Failure.StorageFull=>"可用空间不足，请释放空间或另选目录。",
                Failure.LibraryBusy=>"目标库正在使用，请先关闭占用它的窗口。",
                Failure.RevisionConflict=>"资料在核对后发生变化，请重新校验并恢复。",
                Failure.IntegrityFailed=>"文件指纹、清单计数或数据库关联校验失败，请检查原库或换用完整备份。",
                _=>"无法完成操作，请检查笔记保存状态、磁盘空间和目录读写权限。"
            }+" 当前库未切换。";
        }
        finally
        {
            protection=null;
            ProtectionBusy.Visibility=Visibility.Collapsed;
            Body.IsEnabled=TopBar.IsEnabled=true;
            BackupPanel.BringIntoView();
        }
        return false;
    }

    private void CreateBackup(object s,RoutedEventArgs e)
    {
        if(ChooseFolder("选择保存位置，将自动新建备份子目录") is string parent)
            Run(()=>CreateBackupAsync(parent));
    }
    private void VerifyBackup(object s,RoutedEventArgs e)
    {
        if(ChooseFolder("选择包含 manifest.json 的备份目录") is string source)
            Run(()=>VerifyBackupAsync(source));
    }
    private void RestoreBackup(object s,RoutedEventArgs e)
    {
        if(ChooseFolder("选择包含 manifest.json 的备份目录") is string source &&
            ChooseFolder("选择恢复位置，将自动创建空白子目录") is string parent)
            Run(()=>RestoreBackupAsync(source,parent));
    }

    private void ResetPreview()
    {
        restoredLibrary=null;
        ActivateLibrary.Visibility=Visibility.Collapsed;
    }
    private Task<bool> CreateBackupAsync(string parent)=>ProtectAsync("保存笔记与阅读位置",async (progress,token)=>{
        ResetPreview();
        var report=await library.BackupAsync(parent,progress,token);
        ProtectionResult.Text=$"已备份并校验  ·  {report.CreatedAt.LocalDateTime:g}\n{Describe(report)}\n{report.Directory}";
    },true);
    private Task<bool> VerifyBackupAsync(string source)=>ProtectAsync("正在核对备份",async (progress,token)=>{
        ResetPreview();
        var report=await library.VerifyBackupAsync(source,progress,token);
        ProtectionResult.Text=$"备份校验通过  ·  {report.CreatedAt.LocalDateTime:g}\n{Describe(report)}\n{report.Directory}";
    });
    private Task<bool> RestoreBackupAsync(string source,string parent)=>ProtectAsync("正在核对备份",async (progress,token)=>{
        ResetPreview();
        restoredLibrary=await library.RestoreAsync(source,parent,progress,token);
        ProtectionResult.Text=$"已恢复并重建检索，当前库仍在使用。\n{Describe(restoredLibrary.Snapshot)}\n恢复库  {restoredLibrary.Directory}";
        ActivateLibrary.Visibility=Visibility.Visible;
    });
    private void ActivateRestore(object s,RoutedEventArgs e)
    {
        if(restoredLibrary is {} preview)Run(()=>ConfirmLibraryAsync(preview));
    }
    private void RollbackLibrary(object s,RoutedEventArgs e)=>Run(async ()=>{
        RestorePreview? previous=null;
        if(await ProtectAsync("核对上一个库的资料与附件",async (_,token)=>{
            ResetPreview();
            previous=await library.PreviousLibraryAsync(token)??throw new WorkbenchException(Failure.FileMissing);
        }) && previous!=null)await ConfirmLibraryAsync(previous);
    });
    private async Task ConfirmLibraryAsync(RestorePreview preview)
    {
        if(MessageBox.Show(this,$"切换后将关闭工作台，下次启动时打开以下资料库。\n{preview.Directory}\n{Describe(preview.Snapshot)}"+
            $"\n\n当前库将保留在原位置，可在设置中切回。\n{library.Paths.Library}\n\n确认切换并关闭？","切换资料库",
            MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
        if(await QueueLibraryAsync(preview))Close();
    }
    private Task<bool> QueueLibraryAsync(RestorePreview preview)=>ProtectAsync("重新核对目标库",async (_,token)=>{
        await library.SelectLibraryAsync(preview,token);
        ProtectionResult.Text="已确认。下次启动时将再次核对目标库。";
    },true);
}
