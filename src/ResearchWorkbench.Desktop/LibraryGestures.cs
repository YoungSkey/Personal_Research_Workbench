using System.Windows.Controls;
using System.Windows.Input;
using System.Diagnostics;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private sealed record PaperDrag(Review[] Papers,ProjectRef? Source);
    private ListBoxItem? pressedRow;
    private bool overTrash;
    private Point dragOrigin;
    private ListBoxItem? hoverProject;
    private bool movingPapers;
    private void SetDropHighlight(ListBoxItem? item)
    {
        if(hoverProject==item)return;
        hoverProject?.ClearValue(BorderBrushProperty);
        hoverProject?.ClearValue(BackgroundProperty);
        hoverProject=item;
        item?.SetResourceReference(BackgroundProperty,"Tint");
        item?.SetResourceReference(BorderBrushProperty,"Link");
    }
    private void LeaveProject(object sender,DragEventArgs e)=>SetDropHighlight(null);
    private PaperDrag? dragCandidate,dragActive;

    private void BeginPaperDrag(object s,MouseButtonEventArgs e)
    {
        if(pane!=0 || filter=="trash" || e.ClickCount!=1 || batchBusy || movingPapers ||
           protection!=null || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ||
           ItemsControl.ContainerFromElement(Local,e.OriginalSource as DependencyObject) is not ListBoxItem {DataContext:PaperLine} item)return;
        if(Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && !item.IsSelected)return;
        e.Handled=StartPaperDrag(item,e.GetPosition(this));
    }
    private bool StartPaperDrag(ListBoxItem item,Point origin)
    {
        if(item.DataContext is not PaperLine row || row.Paper.Deleted!=null)return false;
        dragOrigin=origin;
        bool selected=item.IsSelected;
        if(!selected)Local.SelectedItem=row;
        var papers=selected?Selection():[row.Paper];
        if(papers.Length==0 || !Local.CaptureMouse())return false;
        pressedRow=item;
        dragCandidate=new(papers.Select(p=>p.Review).ToArray(),filter=="project"?vm.Scope:null);
        Local.Focus();
        return true;
    }
    private void TryPaperDrag(object s,MouseEventArgs e)
    {
        if(dragCandidate==null)return;
        if(e.LeftButton!=MouseButtonState.Pressed || pane!=0){CancelPaperDrag();return;}
        TrackPaperDrag(e.GetPosition(this));
        e.Handled=true;
    }
    private void TrackPaperDrag(Point position)
    {
        if(dragCandidate==null)return;
        if(dragActive==null)
        {
            var delta=position-dragOrigin;
            if(Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            dragActive=dragCandidate;
            Layout();
            UpdateLayout();
        }
        var p=TranslatePoint(position,Projects);
        var scroll=TranslatePoint(position,LibraryNavScroll);
        bool inside=scroll.X>=0 && scroll.X<LibraryNavScroll.ActualWidth && scroll.Y>=0 && scroll.Y<LibraryNavScroll.ActualHeight;
        if(inside && scroll.Y<22)LibraryNavScroll.LineUp();
        if(inside && scroll.Y>LibraryNavScroll.ActualHeight-22)LibraryNavScroll.LineDown();
        var item=inside && Projects.InputHitTest(p) is DependencyObject hit?
            ItemsControl.ContainerFromElement(Projects,hit) as ListBoxItem:null;
        overTrash=TrashNav.InputHitTest(TranslatePoint(position,TrashNav))!=null;
        var target=(item?.DataContext as ProjectLine)?.Project;
        if(target?.Id==dragActive.Source?.Id)target=null;
        SetDropHighlight(target==null?null:item);
        if(overTrash)TrashNav.SetResourceReference(BorderBrushProperty,"Danger");
        else TrashNav.ClearValue(BorderBrushProperty);
        bool add=dragActive.Source==null || Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        Local.Cursor=overTrash?Cursors.Hand:target==null?Cursors.SizeAll:add?Cursors.Cross:Cursors.Hand;
        vm.Message=$"{dragActive.Papers.Length} 篇 · "+(overTrash?"松开后确认移至回收站":
            target==null?"拖至课题或回收站 · Esc 取消":(add?"添加至":"移动至")+target.Path);
    }
    private void EndPaperDrag(object s,MouseButtonEventArgs e)
    {
        if(dragCandidate==null)return;
        e.Handled=true;
        if(dragActive!=null)TrackPaperDrag(e.GetPosition(this));
        CompletePaperDrag(Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
    }
    private void CompletePaperDrag(bool control)
    {
        var drag=dragActive;
        var target=(hoverProject?.DataContext as ProjectLine)?.Project;
        bool trash=overTrash;
        var row=pressedRow;
        CancelPaperDrag();
        if(drag==null && row!=null)
        {
            if(control)row.IsSelected=false;
            else {Local.UnselectAll();row.IsSelected=true;}
            return;
        }
        if(drag==null || movingPapers || pane!=0 || protection!=null)return;
        if(trash)Run(()=>TrashDroppedAsync(drag));
        else if(target!=null)Run(()=>MoveDroppedAsync(drag,target,control || drag.Source==null));
    }
    private void LostPaperCapture(object s,MouseEventArgs e)
    {
        if(dragCandidate!=null && !Local.IsMouseCaptured)CancelPaperDrag();
    }
    private void CancelPaperDrag()
    {
        bool active=dragActive!=null;
        dragActive=dragCandidate=null;
        pressedRow=null;
        overTrash=false;
        if(Local.IsMouseCaptured)Local.ReleaseMouseCapture();
        if(!active)return;
        Local.ClearValue(CursorProperty);
        TrashNav.ClearValue(BorderBrushProperty);
        SetDropHighlight(null);
        Layout();
        vm.Message="已取消拖动。";
    }
    private async Task TrashDroppedAsync(PaperDrag drag)
    {
        movingPapers=true;
        try
        {
            string titles=string.Join("、",drag.Papers.Take(3).Select(p=>catalog.FirstOrDefault(x=>x.Id==p.Id)?.Title));
            var confirm=new LibraryDialog(this,"移至回收站",$"将 {drag.Papers.Length} 篇论文从所有课题移至回收站？可恢复，用户原件不变。", "移至回收站");
            confirm.Height=310;
            confirm.Hint.Text+="\n"+titles+(drag.Papers.Length>3?" 等":"");
            if(confirm.ShowDialog()!=true)return;
            await FlushNotesAsync();
            if(drag.Papers.Any(p=>p.Id==vm.Current?.Id))await RememberAsync();
            await library.TrashPapersAsync(drag.Papers);
            foreach(var paper in drag.Papers)await ForgetPaperTabsAsync(paper.Id);
            await SyncChangesAsync();
            Navigate(0);
            vm.Message=$"已将 {drag.Papers.Length} 篇论文移至回收站，可在左侧恢复。";
        }
        finally {movingPapers=false;}
    }

    private ProjectRef? DropProject(DragEventArgs e)=>
        ItemsControl.ContainerFromElement(Projects,e.OriginalSource as DependencyObject) is ListBoxItem {DataContext:ProjectLine line}?line.Project:null;
    private void LibraryDragOver(object sender,DragEventArgs e)
    {
        e.Handled=true;
        e.Effects=DragDropEffects.None;
        if(batchBusy || movingPapers || pane!=0 || protection!=null || InTrash)return;
        if(sender==Projects && e.RoutedEvent==DragDrop.PreviewDragOverEvent)
        {
            var y=e.GetPosition(LibraryNavScroll).Y;
            if(y<26)LibraryNavScroll.LineUp();
            if(y>LibraryNavScroll.ActualHeight-26)LibraryNavScroll.LineDown();
            SetDropHighlight(ItemsControl.ContainerFromElement(Projects,e.OriginalSource as DependencyObject) as ListBoxItem);
        }
        var project=sender==Projects?DropProject(e):null;
        if(sender==Projects && project==null)return;
        if((project!=null || filter!="trash") && e.AllowedEffects.HasFlag(DragDropEffects.Copy) && e.Data.GetDataPresent(DataFormats.FileDrop,false))
            e.Effects=DragDropEffects.Copy;
    }
    private void LibraryDrop(object sender,DragEventArgs e)
    {
        SetDropHighlight(null);
        LibraryDragOver(sender,e);
        if(e.Effects==DragDropEffects.None)return;
        var target=sender==Projects?DropProject(e):filter=="project"?vm.Scope:null;
        if(e.Data.GetData(DataFormats.FileDrop,false) is string[] files)
            Run(()=>ImportDroppedAsync(files,target));
    }

    private async Task MoveDroppedAsync(PaperDrag drag,ProjectRef target,bool copy)
    {
        if(movingPapers)return;
        movingPapers=true;
        try
        {
            await FlushNotesAsync();
            await library.MovePapersAsync(drag.Papers,copy?null:drag.Source,target);
            await SyncChangesAsync();
            if(pane==0)
            {
                SelectFilter("project",target);
                RenderLibrary(drag.Papers[0].Id);
            }
            vm.Message=$"{drag.Papers.Length} 篇论文已{(copy?"添加":"移动")}至「{target.Path}」。";
        }
        finally {movingPapers=false;}
    }

    private async Task ImportDroppedAsync(string[] files,ProjectRef? target)
    {
        if(batchBusy || files.Length==0 || InTrash)return;
        if(batch.Any(c=>c.Available || c.Status is "待校对" or "疑似重复"))
        {
            Navigate(6);
            vm.Message="请先处理导入预览中的条目，再拖入新文件。";
            return;
        }
        bool direct=files.All(f=>Path.GetExtension(f).Equals(".pdf",StringComparison.OrdinalIgnoreCase));
        if(target!=null)SelectFilter("project",target);
        else SelectFilter("inbox");
        batch.Clear();
        BatchClick(this,new());
        await BatchWorkAsync(async token=>
        {
            await PreviewFilesAsync(files,token,direct);
            if(direct)await CommitFilesAsync(token);
        });
        if(direct && batch.Count>0 && batch.All(c=>c.Status=="已导入"))
        {
            Navigate(0);
            RenderLibrary(batch[0].PaperId);
            vm.Message=$"已导入 {batch.Count} 篇 · {target?.Path??"收件箱"}";
        }
        else if(direct)vm.Message="已保存有效论文。请核对其余条目的状态。";
    }

    private async Task RefreshFoldersAsync(CancellationToken token=default)
    {
        LibraryFolder.Text=library.Paths.Library;
        try
        {
            int count=await library.SyncFoldersAsync(token);
            FolderResult.Text=$"已同步 {count} 份 PDF · 多课题各保留一份副本，原件由工作台管理。";
        }
        catch(Exception ex)when(ex is WorkbenchException or IOException or UnauthorizedAccessException)
        {
            audit.Record(EventName.Error,ex is WorkbenchException w?w.Code:Failure.WriteFailed);
            vm.Message=FolderResult.Text="课题目录同步未完成。请检查空间、权限和占用，前往设置重试。";
        }
    }
    private void SyncFoldersClick(object s,RoutedEventArgs e)=>Run(()=>ProtectAsync("同步课题目录",(_,token)=>RefreshFoldersAsync(token)));
    private void OpenFolderClick(object s,RoutedEventArgs e)=>Run(()=>
    {
        if(!Directory.Exists(library.Paths.Library))throw new WorkbenchException(Failure.FileMissing);
        Process.Start(new ProcessStartInfo("explorer.exe"){UseShellExecute=false,ArgumentList={library.Paths.Library}});
        return Task.CompletedTask;
    });
    private void ChangeFolderClick(object s,RoutedEventArgs e)
    {
        if(ChooseFolder("选择新位置，将在其中创建文献库子目录，原库仍保留") is not string parent)return;
        Run(async ()=>
        {
            RestorePreview? target=null;
            bool ok=await ProtectAsync("复制文献库并核对文件",async (progress,token)=>
            {
                ResetPreview();
                target=await library.CopyLibraryAsync(parent,progress,token);
                ProtectionResult.Text="新库已校验，原库仍保留。\n"+target.Directory;
            },true);
            if(ok && target!=null)await ConfirmLibraryAsync(target);
        });
    }
}
