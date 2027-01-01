using System.Windows.Controls;

namespace ResearchWorkbench.Desktop;

internal enum NoticeKind { Information, Success, Confirmation, Warning, Destructive }

public partial class Notice : Window
{
    private readonly NoticeKind kind;

    private Notice(Window? owner,string message,string title,string? action,NoticeKind kind)
    {
        InitializeComponent();
        this.kind=kind;
        if(owner!=null)Owner=owner;
        else {WindowStartupLocation=WindowStartupLocation.CenterScreen;ShowInTaskbar=true;}
        Title=title;
        MaxWidth=SystemParameters.WorkArea.Width;
        MaxHeight=Math.Min(540,SystemParameters.WorkArea.Height);
        Body.Text=message;
        Proceed.Content=action??"知道了";
        if(action==null)
        {
            Cancel.Visibility=Visibility.Collapsed;
            Proceed.IsDefault=true;
            Proceed.IsCancel=true;
        }
        else if(kind==NoticeKind.Destructive)
        {
            Proceed.Style=(Style)FindResource("Destructive");
        }
        WindowFrame.Attach(this,kind switch
        {
            NoticeKind.Destructive=>"Trash",NoticeKind.Warning=>"Warning",
            NoticeKind.Success=>"Check",NoticeKind.Confirmation=>"Info",_=>"Info"
        });
        Loaded+=(_,_)=>{if(action==null)Proceed.Focus();else Cancel.Focus();};
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if(GetTemplateChild("CaptionBadge") is Border badge)
            badge.SetResourceReference(Border.BackgroundProperty,kind switch
            {
                NoticeKind.Destructive=>"Danger",NoticeKind.Warning=>"Warn",
                NoticeKind.Success=>"Good",_=>"Accent"
            });
    }

    private void ProceedClick(object sender,RoutedEventArgs e)=>DialogResult=true;

    internal static bool Ask(Window? owner,string message,string title,string action,NoticeKind kind=NoticeKind.Confirmation)
        =>new Notice(owner,message,title,action,kind).ShowDialog()==true;

    internal static void Inform(Window? owner,string message,string title,NoticeKind kind=NoticeKind.Information)
        =>new Notice(owner,message,title,null,kind).ShowDialog();
}
