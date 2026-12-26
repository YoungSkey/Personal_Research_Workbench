using System.Windows.Controls;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private sealed class ProjectChoiceLine(string id,string name,bool chosen)
    {
        public string Id=>id;
        public string Name=>name;
        public bool Chosen {get;set;}=chosen;
    }

    private ProjectChoiceLine[] ProjectChoices(string[] selected)
    {
        var known=vm.Projects.Select(p=>new ProjectChoiceLine(p.Id,p.Path,selected.Contains(p.Id))).ToList();
        foreach(var missing in selected.Where(id=>!known.Any(p=>p.Id==id)))
            known.Add(new(missing,"课题已不可用，请取消勾选",true));
        return known.ToArray();
    }

    private bool settingCitationProjects;
    private void ShowCitationProjects()
    {
        settingCitationProjects=true;
        try
        {
            CitationProjects.ItemsSource=ProjectChoices(vm.CitationProjectIds);
            NoCitationProjects.Visibility=Show(vm.Projects.Length==0 && vm.CitationProjectIds.Length==0);
            EditScope.Visibility=Visibility.Visible;
            EditScope.Text=vm.CitationProjectIds.Length==0?"未分类文献":$"已选 {vm.CitationProjectIds.Length} 个课题";
        }
        finally{settingCitationProjects=false;}
    }
    private void CitationProjectChanged(object sender,RoutedEventArgs e)
    {
        if(settingCitationProjects || pane!=3 || saving || sender is not CheckBox {DataContext:ProjectChoiceLine line} checkbox ||
            CitationProjects.ItemsSource is not ProjectChoiceLine[] rows || !rows.Contains(line))return;
        line.Chosen=checkbox.IsChecked==true;
        var chosen=rows.Where(x=>x.Chosen).Select(x=>x.Id).ToArray();
        if(vm.CitationProjectIds.ToHashSet().SetEquals(chosen))return;
        vm.SetCitationProjects(chosen);
        EditScope.Text=chosen.Length==0?"未分类文献":$"已选 {chosen.Length} 个课题";
    }

    private string[] batchProjectIds=[];
    private Candidate WithProjects(Candidate row,string[] ids)=>row with {
        Projects=ids.Distinct(StringComparer.Ordinal).ToArray(),
        ProjectSummary=ids.Length==0?"未分类文献":string.Join("、",ids.Select(id=>vm.Projects.FirstOrDefault(p=>p.Id==id)?.Path??"已不可用课题"))};
    private void AddCandidate(Candidate row)=>batch.Add(WithProjects(row,batchProjectIds));
    private void UpdateBatchProjects()
    {
        if(BatchProjectSummary==null)return;
        for(int i=0;i<batch.Count;i++)
        {
            var refreshed=WithProjects(batch[i],batch[i].Projects);
            if(refreshed.ProjectSummary!=batch[i].ProjectSummary)batch[i]=refreshed;
        }
        var names=batchProjectIds.Select(id=>vm.Projects.FirstOrDefault(p=>p.Id==id)?.Path??"已不可用课题").ToArray();
        BatchProjectSummary.Text=names.Length==0?"新增默认：未分类文献":names.Length<=2?"新增默认："+string.Join("、",names):$"新增默认：{names.Length} 个课题";
        BatchProjectSummary.ToolTip=names.Length==0?"不指定课题，导入后仍可分类。":string.Join("\n",names);
    }
    private void ChooseBatchProjects(object sender,RoutedEventArgs e)
    {
        if(batchBusy || saving || pane!=6)return;
        var selected=batch.Where(c=>c.Include && c.Available && c.PaperId==null).ToArray();
        if(selected.Length==0){vm.Message="请先勾选需要设置课题的待导入项目。";return;}
        var choices=ProjectChoices([]);
        var dialog=new LibraryDialog(this,"批量设置课题",$"仅应用于当前勾选的 {selected.Length} 项，不影响未勾选项、已导入文献或新增默认课题。","应用"){Height=500};
        dialog.Choose("操作方式",["追加课题（保留各项原有归属）","替换课题（未选课题即未分类）"]);
        dialog.ProjectChecklist.Visibility=Visibility.Visible;
        dialog.ProjectChecklist.ItemsSource=choices;
        if(choices.Length==0)dialog.Summary.Text="当前没有课题，可先收录到未分类文献。";
        if(dialog.ShowDialog()!=true)return;
        var ids=choices.Where(p=>p.Chosen).Select(p=>p.Id).ToArray();
        foreach(var row in selected)
        {
            int index=batch.IndexOf(row);
            if(index>=0)batch[index]=WithProjects(row,dialog.Choice.SelectedIndex==0?row.Projects.Union(ids).ToArray():ids);
        }
        BatchHint();
    }
}
