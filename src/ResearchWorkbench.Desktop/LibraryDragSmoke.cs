using System.Windows.Controls;
using System.Windows.Input;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private Point MiddleOf(FrameworkElement row)=>row.TranslatePoint(new Point(row.ActualWidth/2,row.ActualHeight/2),this);
    private void StartRowGesture(PaperView paper)
    {
        var row=Local.Items.Cast<PaperLine>().Single(p=>p.Paper.Id==paper.Id);
        Local.SelectedItem=row;
        Local.ScrollIntoView(row);
        UpdateLayout();
        var element=(ListBoxItem)Local.ItemContainerGenerator.ContainerFromItem(row);
        var origin=MiddleOf(element);
        Verify(StartPaperDrag(element,origin),"Loaded paper row captures pointer for drag");
        TrackPaperDrag(new Point(origin.X-20,origin.Y));
    }
    private async Task DragToProjectAsync(PaperView paper,ProjectRef group,bool control)
    {
        StartRowGesture(paper);
        var target=Projects.Items.Cast<ProjectLine>().Single(p=>p.Project.Id==group.Id);
        var item=(ListBoxItem)Projects.ItemContainerGenerator.ContainerFromItem(target);
        item.BringIntoView();
        UpdateLayout();
        TrackPaperDrag(MiddleOf(item));
        Verify(hoverProject==item && !overTrash,"Project row hit-test and drop highlight");
        CompletePaperDrag(control);
        await UntilAsync(()=>!movingPapers);
    }
    private async Task CheckDragRouteAsync(PaperView paper,ProjectRef first,ProjectRef second)
    {
        Width=1440;
        await UntilAsync(()=>Navigation.IsVisible && Local.IsVisible);
        var menu=Menu(Projects,[("新建子课题",()=>{}),("移至回收站",()=>{})]);
        await UntilAsync(()=>menu.IsVisible && menu.ActualWidth>20);
        Verify(menu.Items.Cast<MenuItem>().All(i=>i.FontFamily.Source.Contains("YaHei") && i.ActualWidth>20),
            "Chinese context menu uses a text font");
        menu.IsOpen=false;
        Verify(Visuals<WorkbenchIcon>(LibraryPanel).Any(i=>i.Symbol=="Pdf") &&
            TrashNav.FontFamily.Source.Contains("YaHei"),"List and button icons render separately from text");
        foreach(bool confirm in new[]{false,true})
        {
            StartRowGesture(paper);
            TrackPaperDrag(MiddleOf(TrashNav));
            Verify(overTrash && hoverProject==null,"Trash receives a library row drop");
            var answer=Dispatcher.InvokeAsync(async ()=>
            {
                var dialog=OwnedWindows.OfType<LibraryDialog>().Single(w=>w.Title=="移至回收站");
                if(confirm)
                {
                    await CaptureDialogAsync(dialog,"trash-confirm");
                    dialog.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else dialog.Close();
            }).Task.Unwrap();
            CompletePaperDrag(false);
            await answer;
            await UntilAsync(()=>!movingPapers);
            if(!confirm)Verify(await library.GetAsync(paper.Id)!=null,"Cancel keeps the dragged paper");
        }
        var deleted=(await library.ListAsync(true)).Single(p=>p.Id==paper.Id);
        Verify(deleted.Deleted!=null,"Confirmed drop places paper in recoverable trash");
        await library.SetTrashedAsync(deleted.Id,deleted.Revision,false);
        await SyncChangesAsync(paper.Id);
        SelectFilter("project",first);
        Width=980;
        await UntilAsync(()=>!Navigation.IsVisible);
        await DragToProjectAsync(paper,second,false);
        Width=1440;
        await UntilAsync(()=>Navigation.IsVisible);
    }
}
