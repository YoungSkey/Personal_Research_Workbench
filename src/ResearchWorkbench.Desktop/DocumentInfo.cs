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
    private void UpdateBatchProjects()
    {
        if(BatchProjectSummary==null)return;
        var names=batchProjectIds.Select(id=>vm.Projects.FirstOrDefault(p=>p.Id==id)?.Path??"已不可用课题").ToArray();
        BatchProjectSummary.Text=names.Length==0?"收入：未分类文献":names.Length<=2?"收入："+string.Join("、",names):$"已选 {names.Length} 个课题";
        BatchProjectSummary.ToolTip=names.Length==0?"不指定课题，导入后仍可分类。":string.Join("\n",names);
    }
    private void ChooseBatchProjects(object sender,RoutedEventArgs e)
    {
        if(batchBusy || saving || pane!=6)return;
        var choices=ProjectChoices(batchProjectIds);
        var dialog=new LibraryDialog(this,"设置导入课题","应用于所有尚未导入的勾选项。可选择多个课题；不选则进入未分类文献。","应用"){Height=480};
        dialog.ProjectChecklist.Visibility=Visibility.Visible;
        dialog.ProjectChecklist.ItemsSource=choices;
        if(choices.Length==0)dialog.Summary.Text="当前没有课题，可先收录到未分类文献。";
        if(dialog.ShowDialog()!=true)return;
        batchProjectIds=choices.Where(p=>p.Chosen).Select(p=>p.Id).ToArray();
        UpdateBatchProjects();
    }
}
