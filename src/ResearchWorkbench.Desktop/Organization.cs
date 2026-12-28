using Microsoft.Win32;
using System.Windows.Controls;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private async Task SyncChangesAsync(string? id=null)
    {
        if(vm.Current is {} open)
        {
            var current=await library.GetAsync(await library.ResolveAsync(open.Id));
            if(current!=null)
            {
                // Preserve the actual reader attachment until the user opens another version.
                vm.Current=current with {AttachmentId=open.AttachmentId,Last=open.Last,Pages=open.Pages,Bytes=open.Bytes};
                vm.DocumentTitle=current.Title;
                if(excerpt is {} part && part.Id==open.Id && current.Id!=open.Id)
                    excerpt=(current.Id,part.Position,part.Text,part.Attachment);
            }
        }
        await RefreshReadingTabsAsync();
        await vm.RefreshAsync(id);
        await ReloadCatalogAsync(id);
        shownMarks=null;
        RefreshInspector();
    }

    private void EditSelected(object s,RoutedEventArgs e)=>Run(async ()=>
    {
        if(Inspected is not {Deleted:null} selected)return;
        await FlushNotesAsync();
        var paper=await library.GetAsync(selected.Id)??throw new WorkbenchException(Failure.TargetChanged);
        Edit(paper.Fields,paper.Review,projectIds:paper.Projects);
    });

    private void EditProjectRow(object sender,RoutedEventArgs e)
    {
        if(sender is FrameworkElement {DataContext:ProjectLine line})Run(()=>ProjectDialogAsync(line.Project));
        e.Handled=true;
    }
    private void DeleteProjectRow(object sender,RoutedEventArgs e)
    {
        if(sender is FrameworkElement {DataContext:ProjectLine line})Run(()=>DeleteProjectAsync(line.Project));
        e.Handled=true;
    }

    private async Task ProjectDialogAsync(ProjectRef? project)
    {
        var excluded=new HashSet<string>();
        if(project!=null)
        {
            excluded.Add(project.Id);
            var descendants=vm.Projects.ToLookup(x=>x.ParentId);
            var queue=new Queue<string>();
            queue.Enqueue(project.Id);
            while(queue.TryDequeue(out var parentId))
                foreach(var child in descendants[parentId])
                    if(excluded.Add(child.Id))queue.Enqueue(child.Id);
        }
        var parents=vm.Projects.Where(p=>!excluded.Contains(p.Id)).ToArray();
        bool create=project==null;
        var dialog=new LibraryDialog(this,create?"新建课题":"修改课题","同一层级的课题名不能重复。移动时，子课题随父课题一起移动。",create?"创建课题":"保存修改");
        dialog.Choose("上级课题",["独立课题（顶层）",..parents.Select(p=>p.Path)],
            Array.FindIndex(parents,p=>p.Id==project?.ParentId)+1);
        dialog.TextInputField("课题名称",project?.Name??"");
        dialog.ProjectAppearance(project?.Description??"",project?.Color??"#527CA8");
        string? Parent()=>dialog.Choice.SelectedIndex>0?parents[dialog.Choice.SelectedIndex-1].Id:null;
        void Validate()
        {
            var name=dialog.Input.Text.Trim();
            bool validName=name.Length>0 && !vm.Projects.Any(p=>p.ParentId==Parent() && p.Name==name && p.Id!=project?.Id);
            bool color=System.Text.RegularExpressions.Regex.IsMatch(dialog.ProjectColor.Text,@"\A#[0-9a-fA-F]{6}\z");
            dialog.Confirm.IsEnabled=validName && color && dialog.Choice.SelectedIndex>=0;
            dialog.Summary.Text=!validName?"请输入本层未使用的课题名称。":!color?"请输入有效的 #RRGGBB 颜色代码。":"";
            dialog.Summary.Visibility=Show(dialog.Summary.Text!="");
        }
        dialog.Input.TextChanged+=(_,_)=>Validate();
        dialog.ProjectColor.TextChanged+=(_,_)=>Validate();
        dialog.Choice.SelectionChanged+=(_,_)=>Validate();
        Validate();
        if(dialog.ShowDialog()!=true)return;
        string? parent=Parent();
        var name=dialog.Input.Text.Trim();
        string id;
        if(project==null)id=(await library.CreateProjectAsync(name,parent,dialog.ProjectDescription.Text,dialog.ProjectColor.Text)).Id;
        else
        {
            id=project.Id;
            await library.ChangeProjectAsync(project,name,parent,description:dialog.ProjectDescription.Text,color:dialog.ProjectColor.Text);
        }
        vm.Projects=await library.ProjectsAsync();
        await ReloadCatalogAsync();
        SelectFilter("project",vm.Projects.Single(x=>x.Id==id));
        vm.Message=create?"课题已创建。":"已更新课题。";
    }

    private async Task DeleteProjectAsync(ProjectRef project)
    {
        int count=catalog.Count(p=>p.Projects.Contains(project.Id));
        int children=vm.Projects.Count(p=>p.ParentId==project.Id);
        var confirm=new LibraryDialog(this,"删除课题",$"删除「{project.Path}」？","删除课题");
        confirm.Summary.Text=$"{children} 个直接子课题将上移一级。{count} 篇在库文献将解除这项归属。论文和附件均保留。";
        if(confirm.ShowDialog()!=true)return;
        await FlushNotesAsync();
        await library.ChangeProjectAsync(project,project.Name,project.ParentId,true);
        vm.Projects=await library.ProjectsAsync();
        SelectFilter("all");
        await SyncChangesAsync();
        vm.Message="已删除课题，无其他归属的文献可在未分类文献查看。";
    }

    private PaperView[] Selection()=>pane==0?Local.SelectedItems.OfType<PaperLine>().Select(row=>row.Paper).ToArray():
        Inspected is {} p?[p]:[];

    private void DocumentInfoClick(object sender,RoutedEventArgs e)
    {
        if(InTrash || saving || pane!=0)return;
        if(Local.SelectedItems.Count>1)OrganizeClick(sender,e);
        else EditSelected(sender,e);
    }

    private void OrganizeClick(object sender,RoutedEventArgs e)=>Run(async ()=>
    {
        var ids=Selection().Select(p=>p.Id).ToArray();
        if(ids.Length==0)return;
        await FlushNotesAsync();
        var selected=ids.Select(id=>catalog.Single(p=>p.Id==id).Review).ToArray();
        var dlg=new LibraryDialog(this,"批量分类",$"已选 {ids.Length} 篇。移出课题只解除归属，原始文件保留。标签与笔记中的 #标签 同步。","应用");
        dlg.Actions("操作",["加入课题","移出课题","添加标签","移除标签"],vm.Projects.Length>0?0:2);
        dlg.Choose("课题",vm.Projects.Select(p=>p.Path).ToArray(),Math.Max(0,Array.FindIndex(vm.Projects,p=>p.Id==vm.Scope?.Id)));
        dlg.TextInputField("标签名称（1–32 个文字、数字、下划线或短横线）");
        void Update()
        {
            bool label=dlg.Operation.SelectedIndex>1;
            dlg.ChoiceArea.Visibility=Show(!label);
            dlg.InputArea.Visibility=Show(label);
            dlg.Confirm.IsEnabled=label || dlg.Choice.SelectedIndex>=0;
        }
        dlg.Operation.SelectionChanged+=(_,_)=>Update();
        Update();
        if(dlg.ShowDialog()!=true)return;
        int action=dlg.Operation.SelectedIndex;
        await library.OrganizeAsync(selected,action<2?vm.Projects[dlg.Choice.SelectedIndex].Id:null,
            action is 1 or 3,action>1?dlg.Input.Text.Trim().TrimStart('#'):null);
        await SyncChangesAsync(ids[0]);
        vm.Message=$"已处理 {ids.Length} 篇文献。";
    });

    private sealed class FieldChoice(string key,string name,string first,string second)
    {
        public string Key=>key;
        public string Name=>name;
        public string First=>first==""?"（空）":first;
        public string Second=>second==""?"（空）":second;
        public bool Take {get;set;}=first=="" && second!="";
        public bool Keep {get=>!Take;set=>Take=!value;}
    }

    private LibraryDialog ComparisonDialog(Comparison preview)
    {
        var x=preview.First.Fields;
        var y=preview.Second.Fields;
        FieldChoice[] fields=[
            new("Title","题名",x.Title,y.Title),new("Authors","作者",x.Authors,y.Authors),
            new("Year","年份",x.Year?.ToString()??"",y.Year?.ToString()??""),new("Venue","刊会",x.Venue,y.Venue),
            new("Doi","DOI",x.Doi,y.Doi),new("Volume","卷",x.Volume,y.Volume),new("Issue","期",x.Issue,y.Issue),
            new("Pages","页码",x.Pages,y.Pages),new("Abstract","摘要",x.Abstract,y.Abstract)];
        var dlg=new LibraryDialog(this,"核对两条题录","逐行选择保留的值。合并后使用左侧条目编号，保留双方的附件、来源、课题和笔记。仅关联版本会保留两条独立题录。","确认合并","仅关联版本")
            {Width=860,Height=660};
        string Info(PaperView p,int sources)=>$"{WorkspaceModel.Label(p.Fields.Source)} · {sources} 条来源 · {p.AttachmentCount} 个附件 · {p.Fields.Note.Length} 字笔记 · {Row(p).Project}";
        dlg.Summary.Text="左侧    "+Info(preview.First,preview.FirstSources)+"\n右侧    "+Info(preview.Second,preview.SecondSources);
        dlg.Fields.ItemsSource=fields;
        return dlg;
    }

    private static MergeDecision Decision(Comparison preview,LibraryDialog dialog)=>new(Keys.New(),
        preview.First.Review,preview.Second.Review,dialog.Fields.ItemsSource.Cast<FieldChoice>()
            .Where(x=>x.Take).Select(x=>x.Key).ToArray(),dialog.AlternateChosen);

    private void CompareClick(object sender,RoutedEventArgs e)=>Run(async ()=>
    {
        var selected=Selection();
        if(selected.Length is 0 or >2){vm.Message="请选择一篇查重，或按 Ctrl 选择两篇比较。";return;}
        await FlushNotesAsync();
        var first=selected[0];
        string? other=selected.ElementAtOrDefault(1)?.Id;
        if(other==null)
        {
            string key=Terms.Key(first.Title),doi=Terms.Doi(first.Fields.Doi);
            var links=await library.RelatedAsync(first.Id);
            var candidates=catalog.Where(p=>p.Id!=first.Id)
                .OrderByDescending(p=>doi!="" && Terms.Doi(p.Fields.Doi)==doi)
                .ThenByDescending(p=>Terms.Key(p.Title)==key)
                .ThenByDescending(p=>links.Contains(p.Id))
                .ThenByDescending(p=>Terms.Key(p.Title).Contains(key) || key.Contains(Terms.Key(p.Title)))
                .ThenByDescending(p=>p.Fields.Authors==first.Fields.Authors && p.Fields.Year==first.Fields.Year).ToArray();
            if(candidates.Length==0){vm.Message="没有其他可比较的条目。";return;}
            var choose=new LibraryDialog(this,"选择比较对象",first.Title,"比较"){Height=330};
            choose.Choose("相同 DOI 和题名优先，也可以按住 Ctrl 在库中直接选择两篇",candidates.Select(p=>
                (links.Contains(p.Id)?"已关联 · ":"") + p.Title+"   "+p.Fields.Year+"   "+p.Fields.Authors).ToArray());
            if(choose.ShowDialog()!=true)return;
            other=candidates[choose.Choice.SelectedIndex].Id;
        }
        var preview=await library.CompareAsync(first.Id,other);
        var dialog=ComparisonDialog(preview);
        if(dialog.ShowDialog()!=true)return;
        var decision=Decision(preview,dialog);
        if(!decision.LinkOnly && preview.First.Fields.Note.Length+preview.Second.Fields.Note.Length+2>64002 &&
            preview.First.Fields.Note!="" && preview.Second.Fields.Note!="")
        {vm.Message="两条笔记合并后超过长度限制。请先整理笔记，或仅关联版本。";return;}
        if(!decision.LinkOnly && MessageBox.Show(this,"保留「"+(decision.UseOther.Contains("Title")?preview.Second.Title:preview.First.Title)+
            $"」，合并为一条记录并保留 {preview.First.AttachmentCount+preview.Second.AttachmentCount} 个附件。合并后无法自动拆分。",
            "确认合并",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
        string id=await library.MergeAsync(decision);
        if(!decision.LinkOnly && collected?.Id==other)collected=(id,collected.Value.Parent);
        vm.Reset();
        LibraryQuery="";
        await SyncChangesAsync(id);
        vm.Message=decision.LinkOnly?"版本已关联，两条题录均保留。":"合并完成，版本和笔记已保留。";
    });

    private static readonly string[] VersionKeys=["Unknown","Preprint","Accepted","Published"];
    private static readonly string[] VersionNames=["未标记","预印本","接受稿","正式版"];
    private static string VersionName(string key)=>VersionNames[Math.Max(0,Array.IndexOf(VersionKeys,key))];

    private async Task OpenVersionAsync(PaperView p,VersionView v,Position? location=null)
    {
        await OpenAsync(p with {AttachmentId=v.Id,Last=v.Last,Pages=v.Pages,Bytes=v.Bytes},location??v.Last??new());
        VersionLabel.Text=v.Role=="Supplement"?"补充材料":VersionName(v.Label);
    }
    private void VersionsClick(object sender,RoutedEventArgs e)=>Run(async ()=>
    {
        if(Inspected is not {} item)return;
        await FlushNotesAsync();
        if(vm.Current?.Id==item.Id)await RememberAsync();
        var p=await library.GetAsync(item.Id)??throw new WorkbenchException(Failure.TargetChanged);
        var versions=await library.VersionsAsync(p.Id);
        if(versions.Length==0){vm.Message="还没有附件，可先补充全文。";return;}
        var dlg=VersionDialog(p,versions);
        if(dlg.ShowDialog()!=true)return;
        var selected=versions[dlg.Choice.SelectedIndex];
        if(dlg.AlternateChosen)
        {
            if(selected.Available){await OpenVersionAsync(p,selected);return;}
            var file=new OpenFileDialog{Title="选择内容相同的 PDF",Filter="PDF|*.pdf"};
            if(file.ShowDialog(this)!=true)return;
            await library.RestoreFileAsync(p.Review,selected.Id,file.FileName,default);
        }
        else
        {
            int n=dlg.Operation.SelectedIndex;
            await library.SetVersionAsync(p.Review,selected.Id,n==4?selected.Label:VersionKeys[n],
                n==4?"Supplement":"Main",dlg.Toggle.IsChecked==true);
            if(reader.Active==selected.Id)VersionLabel.Text=n==4?"补充材料":VersionNames[n];
        }
        await SyncChangesAsync(p.Id);
        vm.Message="已更新附件。重新打开论文时使用默认正文。";
    });

    private LibraryDialog VersionDialog(PaperView p,VersionView[] versions)
    {
        var dlg=new LibraryDialog(this,"文件与版本",p.Title,"保存设置","打开所选版本"){Height=550};
        dlg.Choose("附件",versions.Select((v,i)=>$"{i+1}    {(v.Default?"默认 · ":"")}{(v.Role=="Main"?VersionName(v.Label):"补充材料")}   ·   {v.Pages} 页   ·   {v.Fingerprint[..8]}{(v.Available?"":"    文件缺失或损坏")}").ToArray());
        dlg.Actions("版本或用途",[..VersionNames,"补充材料"]);
        dlg.Toggle.Visibility=Visibility.Visible;
        dlg.Toggle.Content="设为默认正文";
        void Update()
        {
            var v=versions[dlg.Choice.SelectedIndex];
            dlg.Operation.SelectedIndex=v.Role=="Main"?Math.Max(0,Array.IndexOf(VersionKeys,v.Label)):4;
            dlg.Toggle.IsChecked=v.Default && v.Available;
            dlg.Toggle.IsEnabled=v.Available && v.Role=="Main" && !v.Default;
            dlg.Confirm.IsEnabled=v.Available;
            dlg.Operation.IsEnabled=v.Available;
            dlg.Summary.Text=$"{v.Bytes/1024d:N1} KB   ·   {v.References} 个附件引用   ·   "+
                (v.Last==null?"未阅读":$"上次读到第 {v.Last.Page} 页")+
                (v.Available?"\n切换默认正文会保留每个版本的阅读位置。":"\n仅接受指纹相同的原文件，同一文件的其他引用也将恢复。");
            dlg.Alternative.Content=v.Available?"打开所选版本":"重新定位";
        }
        dlg.Operation.SelectionChanged+=(_,_)=>
        {
            var v=versions[dlg.Choice.SelectedIndex];
            bool main=dlg.Operation.SelectedIndex!=4 && v.Available;
            dlg.Toggle.IsEnabled=main && !v.Default;
            if(!main || v.Default)dlg.Toggle.IsChecked=main && v.Default;
        };
        dlg.Choice.SelectionChanged+=(_,_)=>Update();
        Update();
        return dlg;
    }

    private async Task PurgeSelectedAsync(PaperView item)
    {
        var plan=await library.PlanRemovalAsync(item.Review);
        if(MessageBox.Show(this,$"「{item.Title}」有 {plan.Files} 份文件，其中 {plan.Shared} 份仍被引用。"+
            $"\n{(plan.HasNotes?"包含笔记、批注或草稿。":"")}预计可释放 {plan.Reclaimable/1024d:N1} KB。继续清除？",
            "检查影响",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
        if(MessageBox.Show(this,"永久清除该条目、笔记及不再引用的受管文件？此操作不可撤销，库外原件不受影响。",
            "最终确认",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        int pending=await library.PurgeAsync(plan);
        await SyncChangesAsync();
        vm.Message=pending==0?"已清除所选条目。":$"条目已清除，仍有 {pending} 个文件待清理。";
    }
}
