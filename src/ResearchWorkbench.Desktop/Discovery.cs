using Microsoft.Win32;
using System.Windows.Controls;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private PaperView[]? facetSource;
    private ProjectLine[] projectLines=[];
    private TagLine[] tagLines=[];
    private int? yearFilter;
    private bool? fullFilter;
    private string? extraTag;
    private int resultIndex,resultPages=1;
    private CancellationTokenSource? queryCancel;
    private string hitTerm="";
    private Dictionary<string,string>? hits;
    private static Dictionary<string,string> MatchFields(PaperView[] active,PaperView[] deleted,string term,CancellationToken token)
    {
        var fields=new Dictionary<string,string>();
        string doi=Terms.Doi(term);
        foreach(var p in active.Concat(deleted))
        {
            token.ThrowIfCancellationRequested();
            if(LocalMatch.Field(p,term,doi) is {} hit)fields[p.Id]=hit;
        }
        return fields;
    }
    private void SetHits(string term,Dictionary<string,string> found){hitTerm=term;hits=found;}
    private void PreviousResults(object s,RoutedEventArgs e){if(resultIndex>0){resultIndex--;RenderLibrary();Local.ScrollIntoView(Local.Items[0]);}}
    private void NextResults(object s,RoutedEventArgs e){if(resultIndex+1<resultPages){resultIndex++;RenderLibrary();Local.ScrollIntoView(Local.Items[0]);}}
    private void ClearRefinements(){yearFilter=null;fullFilter=null;extraTag=null;resultIndex=0;}
    private void RefineResults()
    {
        var dialog=new LibraryDialog(this,"组合筛选","在当前课题或列表及阅读状态内继续筛选。保留当前检索词。","应用筛选");
        var labels=new[]{"全部标签"}.Concat(tagLines.Select(t=>t.Name)).ToArray();
        dialog.Choose("标签",labels,Math.Max(0,Array.IndexOf(labels,extraTag)));
        dialog.Actions("全文",["全部","有本地 PDF","待补全文"],fullFilter==null?0:fullFilter.Value?1:2);
        dialog.TextInputField("年份（留空为全部）",yearFilter?.ToString()??"");
        dialog.Input.MaxLength=4;
        void CheckYear()=>dialog.Confirm.IsEnabled=dialog.Input.Text=="" ||
            int.TryParse(dialog.Input.Text,out var year) && year is >=1000 and <=9999;
        dialog.Input.TextChanged+=(_,_)=>CheckYear();
        if(dialog.ShowDialog()!=true)return;
        fullFilter=dialog.Operation.SelectedIndex switch{1=>true,2=>false,_=>null};
        extraTag=dialog.Choice.SelectedIndex>0?labels[dialog.Choice.SelectedIndex]:null;
        yearFilter=int.TryParse(dialog.Input.Text,out int n)?n:null;
        resultIndex=0;
        RenderLibrary();
    }
    private void RebuildClick(object s,RoutedEventArgs e)=>Run(async ()=>{
        if(await ProtectAsync("正在重建本地检索",async (_,token)=>{
            int n=await library.RebuildSearchAsync(token);
            await ReloadCatalogAsync();
            vm.Message=ProtectionResult.Text=$"已重建索引，核对通过 {n} 篇文献。";
        },true))await vm.RefreshAsync();
    });

    private LibraryDialog ExportDialog(ExportPlan preview)
    {
        var dialog=new LibraryDialog(this,"导出引文",$"已选 {preview.Count} 篇  ·  UTF-8 编码。仅导出书目信息，跳过笔记、批注、课题和本地文件路径。","选择保存位置");
        dialog.Choose("导出格式",["BibTeX  (.bib)","RIS  (.ris)"]);
        dialog.Summary.Text="导出为期刊文献，保留作者顺序。换行合并为空格。\n\n"+
            (preview.Warnings.Length==0?"核心字段完整":string.Join("\n",preview.Warnings));
        return dialog;
    }
    private async Task ExportSelectionAsync()
    {
        var ids=Selection().Where(p=>p.Deleted==null).Select(p=>p.Id).ToArray();
        if(ids.Length==0){vm.Message="请先在文献库选中要导出的文献。";return;}
        var plan=await library.PrepareExportAsync(ids,"BibTeX");
        var preview=ExportDialog(plan);
        if(preview.ShowDialog()!=true)return;
        bool ris=preview.Choice.SelectedIndex==1;
        if(ris)plan=await library.PrepareExportAsync(ids,"RIS");
        var output=new SaveFileDialog{Title="保存引文",FileName="参考文献",AddExtension=true,
            Filter=ris?"RIS|*.ris":"BibTeX|*.bib",DefaultExt=ris?".ris":".bib",OverwritePrompt=false};
        if(output.ShowDialog(this)!=true)return;
        bool exists=File.Exists(output.FileName);
        if(exists && MessageBox.Show(this,$"确认替换现有文件？\n{output.FileName}","导出引文",MessageBoxButton.OKCancel,
            MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
        await library.ExportAsync(plan,output.FileName,exists);
        vm.Message=$"已导出 {plan.Count} 篇 {plan.Format} 引文，跳过 0 篇。";
    }
}
