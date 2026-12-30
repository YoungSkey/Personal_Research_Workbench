namespace ResearchWorkbench.Desktop;

public partial class LibraryDialog : Window
{
    public bool AlternateChosen {get;private set;}
    public LibraryDialog(Window owner,string title,string description,string action="保存",string? alternate=null)
    {
        InitializeComponent();
        WindowCorners.Attach(this);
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
    private bool projectColorSync;
    public void ProjectAppearance(string description,string color)
    {
        ProjectAppearanceArea.Visibility=Visibility.Visible;
        Height=Math.Min(560,MaxHeight);
        ProjectDescription.Text=description;
        ProjectColor.Text=color;
        ProjectColorTextChanged(ProjectColor,new System.Windows.Controls.TextChangedEventArgs(System.Windows.Controls.TextBox.TextChangedEvent,System.Windows.Controls.UndoAction.None));
    }
    private void ProjectColorChanged(object sender,System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if(!projectColorSync && ProjectColor!=null && ProjectColorChoices.SelectedItem is System.Windows.Controls.ComboBoxItem {Tag:string color} && color!="")
            ProjectColor.Text=color;
    }
    private void ProjectColorTextChanged(object sender,System.Windows.Controls.TextChangedEventArgs e)
    {
        if(ProjectColorChoices==null || ProjectColorPreview==null)return;
        string color=ProjectColor.Text.ToUpperInvariant();
        bool valid=System.Text.RegularExpressions.Regex.IsMatch(color,@"\A#[0-9A-F]{6}\z");
        ProjectColorPreview.Background=valid?new System.Windows.Media.SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color)):System.Windows.Media.Brushes.Transparent;
        projectColorSync=true;
        ProjectColorChoices.SelectedIndex=Enumerable.Range(0,ProjectColorChoices.Items.Count)
            .FirstOrDefault(i=>((System.Windows.Controls.ComboBoxItem)ProjectColorChoices.Items[i]).Tag as string==color,ProjectColorChoices.Items.Count-1);
        projectColorSync=false;
    }
    private void Accept(object sender,RoutedEventArgs e)=>DialogResult=true;
    private void Alternate(object sender,RoutedEventArgs e){AlternateChosen=true;DialogResult=true;}
}
