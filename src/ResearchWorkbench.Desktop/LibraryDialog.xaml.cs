namespace ResearchWorkbench.Desktop;

public partial class LibraryDialog : Window
{
    public bool AlternateChosen {get;private set;}
    public LibraryDialog(Window owner,string title,string description,string action="保存",string? alternate=null)
    {
        InitializeComponent();
        Owner=owner;
        Title=title;
        Hint.Text=description;
        Confirm.Content=action;
        MaxWidth=SystemParameters.WorkArea.Width;
        MaxHeight=SystemParameters.WorkArea.Height;
        if(alternate!=null)
        {
            Alternative.Content=alternate;
            Alternative.Visibility=Visibility.Visible;
        }
        Loaded+=(_,_)=>Cancel.Focus();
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
    private void Accept(object sender,RoutedEventArgs e)=>DialogResult=true;
    private void Alternate(object sender,RoutedEventArgs e){AlternateChosen=true;DialogResult=true;}
}
