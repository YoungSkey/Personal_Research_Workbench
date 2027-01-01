using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private ProjectTree projectTree=new([],[]);
    private readonly HashSet<string> collapsedProjects=new(StringComparer.Ordinal);

    // Render a preorder projection so file and paper drops keep their existing row hit tests.
    private sealed class ProjectLine(ProjectTree.Node node,bool expanded)
    {
        public ProjectTree.Node Node=>node;
        public ProjectRef Project=>node.Project;
        public int Count=>node.Count;
        public string Help=>$"第 {node.Depth+1} 层，{Count} 篇。Shift+F10 打开课题操作。";
        public bool Expanded=>expanded;
        public bool HasChildren=>node.HasChildren;
        public double Angle=>expanded?90:0;
        public string Disclosure=>expanded?"折叠子课题":"展开子课题";
        public double Indent=>node.Depth<=3?node.Depth*16:Math.Min(68,48+(node.Depth-3)*4);
        public Visibility Guide=>node.Depth==0?Visibility.Collapsed:Visibility.Visible;
        public string Tooltip=>Project.Path+(Project.Description==""?"":"\n"+Project.Description)
            +(node.HasChildren?"\n包含所有子课题的文献，同一篇仅计一次。":"");
    }

    private void BuildProjectRows()=>projectLines=projectTree.Visible(collapsedProjects)
        .Select(node=>new ProjectLine(node,node.HasChildren && !collapsedProjects.Contains(node.Project.Id))).ToArray();

    private void BindProjectRows()
    {
        Projects.ItemsSource=projectLines;
        Projects.SelectedItem=filter=="project"?projectLines.FirstOrDefault(p=>p.Project.Id==vm.Scope?.Id):null;
    }

    private void RevealProject(string id)
    {
        bool changed=false;
        for(var p=projectTree.Find(id)?.Parent;p!=null;p=p.Parent)
            changed|=collapsedProjects.Remove(p.Project.Id);
        if(!changed)return;
        BuildProjectRows();
        SavePreferences();
    }

    private void ToggleBranch(object sender,RoutedEventArgs e)
    {
        if(sender is Button {DataContext:ProjectLine row})SetBranch(row,!row.Expanded);
        e.Handled=true;
    }

    private void SetBranch(ProjectLine row,bool expand)
    {
        if(!row.HasChildren || !(expand?collapsedProjects.Remove(row.Project.Id):collapsedProjects.Add(row.Project.Id)))return;
        var scroll=LibraryNavScroll.VerticalOffset;
        bool retainFocus=Projects.IsKeyboardFocusWithin && !Projects.IsMouseCaptured && hoverProject==null;
        bool previous=rendering;
        rendering=true;
        try
        {
            BuildProjectRows();
            BindProjectRows();
            Projects.UpdateLayout();
            if(retainFocus && Projects.SelectedItem is ProjectLine selected)
                (Projects.ItemContainerGenerator.ContainerFromItem(selected) as ListBoxItem)?.Focus();
            LibraryNavScroll.ScrollToVerticalOffset(scroll);
        }
        finally{rendering=previous;}
        SavePreferences();
        if(!Animate || !Projects.IsVisible)return;
        int index=Array.FindIndex(projectLines,p=>p.Project.Id==row.Project.Id);
        if(index<0 || Projects.ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem item)return;
        var arrow=Visuals<WorkbenchIcon>(item).FirstOrDefault(icon=>icon.Symbol=="Next");
        if(arrow!=null)
        {
            var rotation=new RotateTransform(expand?90:0);
            arrow.RenderTransform=rotation;
            rotation.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(expand?0:90,rotation.Angle,
                TimeSpan.FromMilliseconds(120)){FillBehavior=FillBehavior.Stop});
        }
        // Animate only adjacent visible rows, never shift the hit targets during a drag.
        if(dragActive!=null || projectPress!=null || hoverProject!=null)return;
        for(int i=index+1;i<projectLines.Length;i++)
        {
            if(expand && projectLines[i].Node.Depth<=row.Node.Depth)break;
            if(Projects.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem next)break;
            if(next.TranslatePoint(new Point(),LibraryNavScroll).Y>LibraryNavScroll.ActualHeight)break;
            var shift=new TranslateTransform();
            next.RenderTransform=shift;
            shift.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(expand?-8:8,0,TimeSpan.FromMilliseconds(160))
                {EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
            if(expand)Fade(next,160);
        }
    }

    private ProjectRef[] ParentChoices(ProjectRef? current)=>vm.Projects
        .Where(p=>current==null || projectTree.Find(p.Id)?.IsWithin(current.Id)!=true).ToArray();

    private void ProjectKeyDown(object sender,KeyEventArgs e)
    {
        if(Projects.SelectedItem is not ProjectLine row)return;
        if(e.Key==Key.Apps || (e.Key==Key.F10 && Keyboard.Modifiers==ModifierKeys.Shift))
        {
            if(Projects.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item)
                ShowProjectMenu(item,row,PlacementMode.Bottom);
        }
        else if(e.Key==Key.Right && row.HasChildren)
        {
            if(!row.Expanded)SetBranch(row,true);
            else FocusProject(Projects.SelectedIndex+1);
        }
        else if(e.Key==Key.Left)
        {
            if(row.Expanded)SetBranch(row,false);
            else FocusProject(Array.FindIndex(projectLines,p=>p.Project.Id==row.Project.ParentId));
        }
        else if(e.Key==Key.Enter)SelectFilter("project",row.Project);
        else return;
        e.Handled=true;
    }

    private void FocusProject(int index)
    {
        if(index<0 || index>=Projects.Items.Count)return;
        Projects.SelectedIndex=index;
        Projects.ScrollIntoView(Projects.Items[index]);
        (Projects.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem)?.Focus();
    }

    private void MoreProjectClick(object sender,RoutedEventArgs e)
    {
        if(sender is Button {DataContext:ProjectLine row} button)ShowProjectMenu(button,row,PlacementMode.Bottom);
        e.Handled=true;
    }

    private void ProjectRightClick(object sender,MouseButtonEventArgs e)
    {
        if(ItemsControl.ContainerFromElement(Projects,e.OriginalSource as DependencyObject) is not ListBoxItem {DataContext:ProjectLine row} item)return;
        e.Handled=true;
        if(e.ButtonState==MouseButtonState.Released)ShowProjectMenu(item,row,PlacementMode.MousePoint);
    }

    private ContextMenu ShowProjectMenu(UIElement anchor,ProjectLine row,PlacementMode placement)
    {
        var menu=new ContextMenu{PlacementTarget=anchor,Placement=placement};
        void Add(string title,string symbol,Func<ProjectRef,Task> action)
        {
            var entry=new MenuItem{Tag=title};
            var header=new StackPanel{Orientation=Orientation.Horizontal};
            var icon=new WorkbenchIcon{Symbol=symbol,FontSize=16,Margin=new Thickness(2,0,10,0),VerticalAlignment=VerticalAlignment.Center};
            header.Children.Add(icon);
            header.Children.Add(new TextBlock{Text=title,Margin=new Thickness(0,0,16,0)});
            entry.Header=header;
            if(symbol=="Trash")entry.SetResourceReference(ForegroundProperty,"Danger");
            System.Windows.Automation.AutomationProperties.SetName(entry,title);
            entry.Click+=(_,_)=>Run(async ()=>
            {
                if(projectTree.Find(row.Project.Id)?.Project!=row.Project)throw new WorkbenchException(Failure.TargetChanged);
                await action(row.Project);
            });
            menu.Items.Add(entry);
        }
        Add("新建子课题","Add",p=>ProjectDialogAsync(null,p));
        Add("修改课题","Pen",p=>ProjectDialogAsync(p));
        Add("移动课题","Folder",ChooseProjectParentAsync);
        menu.Items.Add(new Separator{Margin=new Thickness(6,4,6,4)});
        Add("删除课题","Trash",DeleteProjectAsync);
        menu.IsOpen=true;
        return menu;
    }

    private string? MoveProblem(ProjectRef project,ProjectRef? parent)
    {
        if(projectTree.Find(project.Id)?.Project!=project ||
           parent!=null && projectTree.Find(parent.Id)?.Project!=parent)return "课题已变更，请重试。";
        if(parent!=null && projectTree.Find(parent.Id)!.IsWithin(project.Id))return "不能移到自身或自己的子课题下。";
        if(project.ParentId==parent?.Id)return "已在该层级。";
        if(vm.Projects.Any(p=>p.ParentId==parent?.Id && p.Name==project.Name))return "目标层级已有同名课题。";
        return null;
    }

    private async Task ChooseProjectParentAsync(ProjectRef project)
    {
        var choices=ParentChoices(project);
        var dialog=new LibraryDialog(this,"移动课题",$"「{project.Name}」及其子课题将一起移动。文献归属保持不变。","确认移动")
            {Height=330};
        dialog.Choose("移至",["独立课题（顶层）",..choices.Select(p=>p.Path)],
            Array.FindIndex(choices,p=>p.Id==project.ParentId)+1);
        ProjectRef? Target()=>dialog.Choice.SelectedIndex>0?choices[dialog.Choice.SelectedIndex-1]:null;
        void Validate()
        {
            var problem=MoveProblem(project,Target());
            dialog.Confirm.IsEnabled=problem==null && dialog.Choice.SelectedIndex>=0;
            dialog.Summary.Text=problem??"";
        }
        dialog.Choice.SelectionChanged+=(_,_)=>Validate();
        Validate();
        if(dialog.ShowDialog()==true)await MoveProjectAsync(project,Target(),true);
    }

    private async Task MoveProjectAsync(ProjectRef project,ProjectRef? destination,bool confirmed=false)
    {
        if(MoveProblem(project,destination) is {} reason){vm.Message=reason;return;}
        var where=destination==null?"顶层":$"「{destination.Path}」下";
        if(!confirmed && !Notice.Ask(this,$"将「{project.Path}」及其子课题移至{where}？文献归属保持不变。",
            "移动课题","确认移动"))return;
        await library.ChangeProjectAsync(project,project.Name,destination?.Id);
        await RefreshProjectAsync(project.Id);
        vm.Message=$"已将「{project.Name}」移至{where}。";
    }
}
