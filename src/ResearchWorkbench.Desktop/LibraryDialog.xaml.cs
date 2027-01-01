using System.Windows.Controls;
using System.Windows.Media;

namespace ResearchWorkbench.Desktop;

public partial class LibraryDialog : Window
{
    public bool AlternateChosen {get;private set;}
    public LibraryDialog(Window owner,string title,string description,string action="保存",string? alternate=null)
    {
        InitializeComponent();
        WindowFrame.Attach(this,title switch
        {
            "新建课题" or "新建子课题" or "移动课题" or "修改课题" or "批量设置课题" or "批量分类"=>"Folder",
            "删除课题" or "移至回收站"=>"Trash",
            "组合筛选"=>"Filter","新建 PPT 分类"=>"Presentation","下载论文 PDF"=>"Pdf",
            "核对两条题录" or "选择比较对象"=>"Copy","文件与版本" or "导出引文"=>"File",
            _=>"Pen"
        });
        Owner=owner;
        Title=title;
        Hint.Text=description;
        Hint.Visibility=description.Length>0?Visibility.Visible:Visibility.Collapsed;
        Confirm.Content=action;
        if(title is "删除课题" or "移至回收站")
        {
            MinHeight=230;
            Width=500;
            SizeToContent=SizeToContent.Height;
            Confirm.Style=(Style)FindResource("Destructive");
            Confirm.Tag="Trash";
        }
        if(title is "新建课题" or "新建子课题")Confirm.Tag="Add";
        if(title=="修改课题")Confirm.Tag="Check";
        MaxWidth=SystemParameters.WorkArea.Width;
        MaxHeight=SystemParameters.WorkArea.Height;
        if(alternate!=null)
        {
            Alternative.Content=alternate;
            Alternative.Visibility=Visibility.Visible;
        }
        Loaded+=(_,_)=>
        {
            if(InputArea.IsVisible && title is ("新建课题" or "新建子课题" or "修改课题" or "新建 PPT 分类"))
            {
                Input.Focus();
                Input.SelectAll();
            }
            else Cancel.Focus();
        };
    }
    public void Choose(string caption,string[] choices,int index=0)
    {
        ChoiceArea.Visibility=Visibility.Visible;
        ChoiceLabel.Text=caption;
        Choice.ItemsSource=choices;
        Choice.SelectedIndex=index;
    }
    public void Actions(string caption,string[] choices,int index=0)
    {
        ActionArea.Visibility=Visibility.Visible;
        ActionLabel.Text=caption;
        Operation.ItemsSource=choices;
        Operation.SelectedIndex=index;
    }
    public void TextInputField(string caption,string value="")
    {
        InputArea.Visibility=Visibility.Visible;
        InputLabel.Text=caption;
        Input.Text=value;
    }
    public void ProjectAppearance(string description,string color)
    {
        Form.Children.Remove(InputArea);
        Form.Children.Insert(0,InputArea);
        ProjectAppearanceArea.Visibility=Visibility.Visible;
        Width=Math.Min(536,MaxWidth);
        Height=Math.Min(594,MaxHeight);
        ProjectDescription.Text=description;
        foreach(var (name,hex) in new[]{("蓝灰","#527CA8"),("蓝色","#2878C8"),("绿色","#16866B"),
            ("紫色","#8A64BD"),("橙色","#C77C32"),("红色","#CB5361")})
        {
            var pick=new Button{Tag=hex,ToolTip=name,Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex))};
            pick.Click+=(_,_)=>ProjectColor.Text=hex;
            ColorPalette.Children.Add(pick);
        }
        ProjectColor.Text=color;
    }

    private void ProjectColorTextChanged(object sender,TextChangedEventArgs e)
    {
        if(ProjectColorPreview==null)return;
        string color=ProjectColor.Text.ToUpperInvariant();
        bool valid=System.Text.RegularExpressions.Regex.IsMatch(color,@"\A#[0-9A-F]{6}\z");
        ProjectColorPreview.Background=valid?new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)):Brushes.Transparent;
        foreach(Button swatch in ColorPalette.Children)
        {
            bool selected=Equals(swatch.Tag,color);
            swatch.Content=selected?"selected":null;
            System.Windows.Automation.AutomationProperties.SetItemStatus(swatch,selected?"已选择":"");
        }
    }
    private void Accept(object sender,RoutedEventArgs e)=>DialogResult=true;
    private void Alternate(object sender,RoutedEventArgs e){AlternateChosen=true;DialogResult=true;}
}
