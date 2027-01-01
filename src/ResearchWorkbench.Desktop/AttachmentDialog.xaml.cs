using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace ResearchWorkbench.Desktop;

public partial class AttachmentDialog : Window
{
    private sealed record Row(PaperView Paper)
    {
        public string Title=>Paper.Title;
        public string Detail=>string.Join("   ·   ",new[]{Paper.Fields.Authors,Paper.Fields.Year?.ToString(),
            Paper.Fields.Doi,Paper.AttachmentId==null?"待补全文":"已有 PDF"}.Where(x=>!string.IsNullOrEmpty(x)));
    }

    private readonly PaperView[] papers;
    private readonly ProjectRef? project;
    private readonly string? contextId;
    private readonly string? suggested;
    private string? ProjectId=>Scope.SelectedIndex==0?project?.Id:null;
    internal AttachmentChoice? Choice {get;private set;}
    internal bool CreateNew {get;private set;}

    internal AttachmentDialog(Window owner,PaperView[] papers,ProjectRef? project,string? contextId,
        string? preferred,string action,string hint,byte[]? png=null,string? metadata=null,string? suggested=null)
    {
        InitializeComponent();
        WindowFrame.Attach(this,"Pdf");
        Owner=owner;
        this.papers=papers;
        this.project=project;
        this.contextId=contextId;
        this.suggested=suggested;
        MaxWidth=SystemParameters.WorkArea.Width;
        MaxHeight=SystemParameters.WorkArea.Height;
        Title=png==null?"选择归属论文":"核对 PDF 归属";
        Confirm.Content=action;
        Hint.Text=hint;
        if(png==null)
        {
            Preview.Visibility=Visibility.Collapsed;
            PreviewColumn.Width=new GridLength(0);
            Width=552;
        }
        else
        {
            using var stream=new MemoryStream(png);
            Thumbnail.Source=BitmapFrame.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
            PdfLabel.Text=metadata;
        }
        if(project!=null)Scope.Items.Add(project.Path);
        Scope.Items.Add("全部文献（保留各自的课题）");
        Scope.SelectedIndex=0;
        Scope.IsEnabled=project!=null;
        Scope.SelectionChanged+=(_,_)=>Filter();
        Query.TextChanged+=(_,_)=>Filter();
        Filter(preferred);
        Loaded+=(_,_)=>Query.Focus();
    }

    private void Filter(string? preferred=null)
    {
        var match=string.IsNullOrWhiteSpace(suggested)?null:papers.FirstOrDefault(p=>p.Deleted==null &&
            (ProjectId==null || p.Projects.Contains(ProjectId)) && p.Title.Equals(suggested,StringComparison.OrdinalIgnoreCase));
        var rows=AttachmentChoice.Candidates(papers,ProjectId,Query.Text,preferred??match?.Id).Select(p=>new Row(p)).ToArray();
        Placeholder.Visibility=Query.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        Papers.ItemsSource=rows;
        Papers.SelectedItem=rows.FirstOrDefault(r=>r.Paper.Id==preferred);
        Empty.Visibility=rows.Length==0?Visibility.Visible:Visibility.Collapsed;
        UpdateDestination();
    }

    private void SelectionChanged(object s,SelectionChangedEventArgs e)=>UpdateDestination();
    private void UpdateDestination()
    {
        Confirm.IsEnabled=Papers.SelectedItem is Row;
        Destination.Text=Papers.SelectedItem is Row row
            ?(ProjectId==null?"保留原课题":project!.Path)+"  /  "+row.Title+
                (row.Paper.AttachmentCount>0?"\n保留已有附件，相同文件只存一份。":"")
            :"请明确选择一篇论文。最多显示 50 条，可继续输入以缩小范围。";
    }
    private void Accept(object s,RoutedEventArgs e)
    {
        if(Papers.SelectedItem is not Row row)return;
        Choice=AttachmentChoice.Capture(row.Paper,ProjectId,contextId);
        DialogResult=true;
    }
    private void CreateCitation(object s,RoutedEventArgs e){CreateNew=true;DialogResult=true;}
}
