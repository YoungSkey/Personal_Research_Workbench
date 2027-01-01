using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    // --sample --smoke --reopen --check-102 in an empty working directory.
    private async Task Check102Async()
    {
        Verify(library.Paths.Sample && (catalog.Length==0 || catalog.Any(p=>p.Title==A)) &&
            !vm.Projects.Any(p=>p.Name=="T2I模型LoRA后门清除"),"Isolated tree fixture");
        Width=1440;
        Height=930;
        Navigate(0);
        SelectFilter("all");
        ProjectLine Row(string id)=>projectLines.Single(p=>p.Project.Id==id);
        ListBoxItem Item(string id)=>(ListBoxItem)Projects.ItemContainerGenerator.ContainerFromItem(Row(id));
        var root=await library.CreateProjectAsync("T2I模型LoRA后门清除",color:"#3268DB");
        var child=await library.CreateProjectAsync("扩散模型的后门触发器反演与修复实验记录",root.Id,color:"#16866B");
        var leaf=await library.CreateProjectAsync("LoRA-Checkpoint-Comparison-2026",child.Id);
        var target=await library.CreateProjectAsync("文献归档");
        var duplicate=await library.CreateProjectAsync(leaf.Name,target.Id);
        await library.SaveAsync(new(Keys.New(),new("扩散模型安全研究综述","陈晓",2026),root.Id));
        await library.SaveAsync(new(Keys.New(),new("跨课题对比实验","林文",2026),null,ProjectIds:[root.Id,child.Id,leaf.Id]));
        var inherited=await library.SaveAsync(new(Keys.New(),new("触发器反演与定位","周清",2025),leaf.Id));
        await RefreshProjectAsync(root.Id);
        // Creation returns a shallow reference. The UI uses the refreshed full paths.
        child=Row(child.Id).Project;
        leaf=Row(leaf.Id).Project;
        UpdateLayout();
        Verify(Row(root.Id).Count==3 && Row(child.Id).Count==2 && Row(leaf.Id).Count==2 && Local.Items.Count==3,
            "Parent view and counts deduplicate direct and nested papers");
        Verify(Row(child.Id).Node.Depth==1 && Row(leaf.Id).Node.Depth==2 && Row(leaf.Id).Indent>Row(child.Id).Indent,
            "Subprojects are nested by real parent identifiers");
        Verify(MoveProblem(root,root)!=null && MoveProblem(root,leaf)!=null && MoveProblem(leaf,target)!=null &&
            MoveProblem(child,root)!=null && MoveProblem(child,target)==null &&
            ParentChoices(root).All(p=>p.Id!=leaf.Id && p.Id!=child.Id && p.Id!=root.Id),
            "Prevent cycles, same parent and sibling name collisions");
        Verify(Math.Abs(LeftWidth.ActualWidth-280)<1,"Default sidebar width");
        void Press(Key key)=>Projects.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(this),Environment.TickCount,key){RoutedEvent=Keyboard.PreviewKeyDownEvent});
        Press(Key.Left);
        Verify(!Row(root.Id).Expanded && Projects.SelectedItem==Row(root.Id),"Left folds current branch");
        Press(Key.Right);
        Press(Key.Right);
        Verify(Projects.SelectedItem==Row(child.Id) && Local.Items.Count==2,"Right opens branch and enters first child");
        Press(Key.Left);
        Press(Key.Left);
        Verify(Projects.SelectedItem==Row(root.Id),"Left navigates back to the parent");
        SetBranch(Row(child.Id),true);
        UpdateLayout();
        void CheckLabel(string id)
        {
            var label=Visuals<TextBlock>(Item(id)).Single(t=>t.Name=="ProjectName");
            Verify(label.Text==Row(id).Project.Name && label.TextTrimming==TextTrimming.None &&
                label.TextWrapping==TextWrapping.Wrap && label.ActualHeight>25 && label.ActualWidth>0 &&
                label.ActualHeight<=Item(id).ActualHeight,"Wrapped project label at "+LeftWidth.ActualWidth+" DIP: "+label.Text);
        }
        CheckLabel(child.Id);
        CheckLabel(leaf.Id);
        SetBranch(Row(target.Id),false);
        await CaptureAsync("102-tree");
        sidebar=220;
        Layout();
        SelectFilter("project",Row(child.Id).Project);
        UpdateLayout();
        CheckLabel(child.Id);
        CheckLabel(leaf.Id);
        Verify(Local.Items.Count==2 && LibraryTitle.Text==child.Name && LibraryTitle.TextTrimming==TextTrimming.None,
            "Full heading and active branch view");
        App.ApplyAppearance(1);
        await CaptureAsync("102-tree-dark");
        App.ApplyAppearance(0);
        SetBranch(Row(root.Id),false);
        Verify(!projectLines.Any(p=>p.Project.Id==child.Id || p.Project.Id==leaf.Id) && Local.Items.Count==2,
            "Hiding a subtree preserves the active filter");
        RememberLeftWidth();
        await preferenceGate.WaitAsync();
        preferenceGate.Release();
        sidebar=DefaultSidebar;
        collapsedProjects.Clear();
        configuring=true;
        await LoadPreferencesAsync();
        Verify(Math.Abs(sidebar-220)<1 && collapsedProjects.SetEquals([root.Id,target.Id]),
            "Persist and restore sidebar width and collapsed branches");
        sidebar=DefaultSidebar;
        Layout();
        SelectFilter("project",Row(root.Id).Project);
        UpdateLayout();
        var menu=ShowProjectMenu(Item(root.Id),Row(root.Id),PlacementMode.Bottom);
        var actions=menu.Items.OfType<MenuItem>().ToArray();
        Verify(actions.Select(m=>m.Tag).SequenceEqual(["新建子课题","修改课题","移动课题","删除课题"]),
            "Context actions are available without permanent icon columns");
        await Task.Delay(200);
        CaptureElement(menu,"102-menu");
        menu.IsOpen=false;
        var fill=Dispatcher.InvokeAsync(()=>
        {
            var d=OwnedWindows.OfType<LibraryDialog>().Single(w=>w.IsVisible);
            try
            {
                Verify(Equals(d.Choice.SelectedItem,Row(root.Id).Project.Path),"New child inherits selected parent");
                d.Input.Text="新增子课题";
                d.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally{if(d.IsVisible)d.Close();}
        });
        await ProjectDialogAsync(null,Row(root.Id).Project);
        await fill;
        var added=projectLines.Single(p=>p.Project.Name=="新增子课题");
        Verify(added.Project.ParentId==root.Id && added==Projects.SelectedItem && Row(root.Id).Expanded,
            "New child reveals its previously collapsed parent and is selected");
        SetBranch(Row(target.Id),true);
        UpdateLayout();
        await Task.Delay(240);
        SelectFilter("project",Row(root.Id).Project);
        await DragToProjectAsync(catalog.Single(p=>p.Id==inherited.PaperId),Row(target.Id).Project,false);
        var links=(await library.GetAsync(inherited.PaperId!))!.Projects;
        Verify(links.Contains(leaf.Id) && links.Contains(target.Id) && !links.Contains(root.Id),
            "Dragging an inherited paper preserves child membership");
        SetBranch(Row(target.Id),false);
        await Task.Delay(230);
        void Drag()
        {
            UpdateLayout();
            BeginProjectDrag(Row(child.Id),MiddleOf(Item(child.Id)));
            TrackProjectDrag(MiddleOf(Item(target.Id)));
            Verify(projectDragging && hoverProject==Item(target.Id) && !overProjectRoot,"Drag targets another project");
        }
        Drag();
        await UntilAsync(()=>Row(target.Id).Expanded);
        Verify(Row(duplicate.Id).Node.Depth==1,"Hover opens a folded target");
        TrackProjectDrag(MiddleOf(Item(target.Id)));
        CancelProjectDrag();
        Verify(!projectDragging && !Projects.IsMouseCaptured && hoverProject==null,"Cancel releases capture and highlights");
        async Task Drop(bool accept)
        {
            Drag();
            if(accept)await CaptureAsync("102-project-drag");
            var answer=Dispatcher.InvokeAsync(()=>
            {
                var d=OwnedWindows.OfType<Notice>().Single(w=>w.IsVisible);
                if(accept)d.Proceed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else d.Close();
            });
            CompleteProjectDrag();
            await answer;
        }
        await Drop(false);
        Verify((await library.ProjectsAsync()).Single(p=>p.Id==child.Id).ParentId==root.Id,"Declined drop makes no changes");
        await Drop(true);
        await UntilAsync(()=>projectTree.Find(child.Id)?.Project.ParentId==target.Id && vm.Scope?.Id==child.Id);
        Verify(Row(leaf.Id).Project.ParentId==child.Id && Row(target.Id).Count==2 && Row(root.Id).Count==2 &&
            (await library.GetAsync(inherited.PaperId!))!.Projects.ToHashSet().SetEquals(links),
            "Confirmed drop moves the full branch, refreshes counts and retains paper links");
        await CaptureAsync("102-moved");
        BeginProjectDrag(Row(child.Id),MiddleOf(Item(child.Id)));
        TrackProjectDrag(MiddleOf(ProjectRootTarget));
        Verify(overProjectRoot && hoverProject==null,"Header is a top-level destination");
        CancelProjectDrag();
        var longest=await library.CreateProjectAsync(string.Concat(Enumerable.Repeat("扩散模型课题实验记录",10)));
        await RefreshProjectAsync(longest.Id);
        UpdateLayout();
        CheckLabel(longest.Id);
        Verify(LibraryTitle.Text.Length==100 && LibraryTitle.ActualHeight>50 && LibraryTitle.ActualWidth<=LibraryPanel.ActualWidth,
            "100-character heading wraps inside the library pane");
        sidebar=420;
        Layout();
        UpdateLayout();
        Verify(Math.Abs(LeftWidth.ActualWidth-420)<1,"Wide sidebar fits a large window");
        LeftSplit.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
            {RoutedEvent=Control.MouseDoubleClickEvent});
        UpdateLayout();
        Verify(Math.Abs(LeftWidth.ActualWidth-280)<1,"Divider reset restores default width");
    }
}
