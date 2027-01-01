using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private ProjectRef? projectPress;
    private Point projectOrigin;
    private bool projectDragging,overProjectRoot;
    private DispatcherTimer? openBranchTimer;
    private string? pendingBranch;

    private void ScheduleBranchOpen(ProjectLine? row)
    {
        string? id=row is {HasChildren:true,Expanded:false}?row.Project.Id:null;
        if(id==pendingBranch)return;
        openBranchTimer?.Stop();
        pendingBranch=id;
        if(id==null)return;
        openBranchTimer??=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(600)};
        openBranchTimer.Tick-=OpenHoveredBranch;
        openBranchTimer.Tick+=OpenHoveredBranch;
        openBranchTimer.Start();
    }

    private void OpenHoveredBranch(object? sender,EventArgs e)
    {
        openBranchTimer?.Stop();
        string? id=pendingBranch;
        pendingBranch=null;
        if(id==null || hoverProject?.DataContext is not ProjectLine row || row.Project.Id!=id || !Projects.IsVisible)return;
        SetBranch(row,true);
        if(projectDragging)TrackProjectDrag(Mouse.GetPosition(this));
        else if(dragActive!=null)TrackPaperDrag(Mouse.GetPosition(this));
        else
        {
            int index=Array.FindIndex(projectLines,p=>p.Project.Id==id);
            SetDropHighlight(index<0?null:Projects.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem);
        }
    }

    private void ProjectPress(object sender,MouseButtonEventArgs e)
    {
        if(pane!=0 || batchBusy || movingPapers || protection!=null || e.OriginalSource is not DependencyObject hit ||
            ItemsControl.ContainerFromElement(Projects,hit) is not ListBoxItem {DataContext:ProjectLine row} item)return;
        // The disclosure and action buttons have their own click behavior.
        for(var current=hit;current!=null && current!=item;
            current=current is Visual?VisualTreeHelper.GetParent(current):LogicalTreeHelper.GetParent(current))
            if(current is ButtonBase)return;
        e.Handled=true;
        if(e.ClickCount==2)
        {
            if(row.HasChildren)SetBranch(row,!row.Expanded);
            return;
        }
        BeginProjectDrag(row,e.GetPosition(this));
    }

    private void BeginProjectDrag(ProjectLine row,Point point)
    {
        if(!Projects.CaptureMouse())return;
        projectOrigin=point;
        projectPress=row.Project;
        projectDragging=false;
    }

    private void ProjectPointerMove(object sender,MouseEventArgs e)
    {
        if(projectPress==null)return;
        if(e.LeftButton!=MouseButtonState.Pressed || pane!=0){CancelProjectDrag();return;}
        TrackProjectDrag(e.GetPosition(this));
        e.Handled=true;
    }

    private ListBoxItem? ProjectUnderPointer(Point position,out bool inNavigation)
    {
        var scroll=TranslatePoint(position,LibraryNavScroll);
        inNavigation=scroll.X>=0 && scroll.X<LibraryNavScroll.ActualWidth && scroll.Y>=0 && scroll.Y<LibraryNavScroll.ActualHeight;
        if(!inNavigation)return null;
        if(scroll.Y<22)LibraryNavScroll.LineUp();
        if(scroll.Y>LibraryNavScroll.ActualHeight-22)LibraryNavScroll.LineDown();
        return Projects.InputHitTest(TranslatePoint(position,Projects)) is DependencyObject hit
            ?ItemsControl.ContainerFromElement(Projects,hit) as ListBoxItem:null;
    }

    private void TrackProjectDrag(Point position)
    {
        if(projectPress==null)return;
        var delta=position-projectOrigin;
        if(!projectDragging && Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance)return;
        projectDragging=true;
        var item=ProjectUnderPointer(position,out bool inside);
        bool root=inside && ProjectRootTarget.InputHitTest(TranslatePoint(position,ProjectRootTarget))!=null;
        var target=(item?.DataContext as ProjectLine)?.Project;
        string? problem=root || target!=null?MoveProblem(projectPress,target):"拖到父课题或「我的课题」顶层";
        overProjectRoot=root && problem==null;
        if(overProjectRoot)ProjectRootTarget.SetResourceReference(Border.BorderBrushProperty,"Link");
        else ProjectRootTarget.BorderBrush=Brushes.Transparent;
        SetDropHighlight(problem==null?item:null);
        Projects.Cursor=problem==null?Cursors.Hand:Cursors.No;
        DragKindIcon.Symbol="Folder";
        PaperDragCount.Text="移动课题 · "+projectPress.Name;
        PaperDragStatus.Text=problem??(root?"移至顶层":"移至 "+target!.Name);
        vm.Message=(problem??(root?"移至顶层":"移至 "+target!.Path))+" · Esc 取消";
        PaperDragCard.Visibility=DragVisualLayer.Visibility=Visibility.Visible;
        PositionDragCard(PaperDragCard,TranslatePoint(position,Root));
    }

    private void ProjectRelease(object sender,MouseButtonEventArgs e)
    {
        if(projectPress==null)return;
        e.Handled=true;
        if(projectDragging)TrackProjectDrag(e.GetPosition(this));
        CompleteProjectDrag();
    }

    private void CompleteProjectDrag()
    {
        var source=projectPress;
        var target=(hoverProject?.DataContext as ProjectLine)?.Project;
        bool root=overProjectRoot,drag=projectDragging;
        CancelProjectDrag();
        if(source==null || pane!=0 || protection!=null || movingPapers)return;
        if(!drag)
        {
            if(projectTree.Find(source.Id) is not {} node)return;
            SelectFilter("project",node.Project);
            if(Projects.IsVisible && Projects.SelectedItem is {} item)
                (Projects.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem)?.Focus();
        }
        else if(root || target!=null)Run(()=>MoveProjectAsync(source,target));
    }

    private void ProjectLostCapture(object sender,MouseEventArgs e)
    {
        if(projectPress!=null && !Projects.IsMouseCaptured)CancelProjectDrag();
    }

    private void CancelProjectDrag()
    {
        projectPress=null;
        if(Projects.IsMouseCaptured)Projects.ReleaseMouseCapture();
        if(!projectDragging)return;
        projectDragging=overProjectRoot=false;
        ProjectRootTarget.BorderBrush=Brushes.Transparent;
        Projects.ClearValue(CursorProperty);
        SetDropHighlight(null);
        HidePaperDragVisual();
        DragKindIcon.Symbol="Library";
        vm.Message="已取消拖动。";
    }
}
