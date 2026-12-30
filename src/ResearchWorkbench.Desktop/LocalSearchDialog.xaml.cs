using System.Windows.Controls;
using System.Windows.Input;

namespace ResearchWorkbench.Desktop;

internal enum LocalSearchAction { Filter, Collect, Locate, Attach, Open }

public partial class LocalSearchDialog : Window
{
    private readonly IWorkspace library;
    private readonly Func<LocalSearchAction,string,PaperView?,Task> requested;
    private CancellationTokenSource? pending;
    private bool loaded,busy,canAdd,canAct;
    internal PaperView? Paper=>SearchResults.SelectedItem as PaperView;
    internal string Term=>SearchInput.Text.Trim();
    internal LocalSearchDialog(IWorkspace library,string term,Func<LocalSearchAction,string,PaperView?,Task> requested)
    {
        this.library=library;
        this.requested=requested;
        InitializeComponent();
        WindowCorners.Attach(this);
        MaxWidth=SystemParameters.WorkArea.Width;
        MaxHeight=SystemParameters.WorkArea.Height;
        SearchInput.Text=term;
        Loaded+=async (_,_)=>{loaded=true;SearchInput.Focus();SearchInput.SelectAll();await SearchAsync(false);};
        Closed+=(_,_)=>{loaded=false;pending?.Cancel();};
    }
    internal void SetTerm(string term){SearchInput.Text=term;SearchInput.SelectAll();}
    internal void SetContext(bool canFilter,bool canAdd,bool canAct)
    {
        this.canAdd=canAdd;this.canAct=canAct;
        FilterHere.Visibility=canFilter?Visibility.Visible:Visibility.Collapsed;
        Collect.Visibility=Attach.Visibility=canAdd?Visibility.Visible:Visibility.Collapsed;
        if(SearchStatus.Text.StartsWith("未找到匹配文献。"))
            SearchStatus.Text=canAdd?"未找到匹配文献。可直接手动收录。":"未找到匹配文献。";
        UpdateActions();
    }
    private async Task SearchAsync(bool debounce)
    {
        if(!loaded)return;
        pending?.Cancel();
        using var cancel=new CancellationTokenSource();
        pending=cancel;
        var term=Term;
        SearchResults.ItemsSource=null;
        SearchStatus.Text="正在查找本地文献…";
        try
        {
            if(debounce)await Task.Delay(120,cancel.Token);
            if(term!="" && !Terms.CanSearch(term)){SearchStatus.Text="请补充题名或 DOI，而不仅是引用编号。";return;}
            var results=await library.SearchAsync(term,null,cancel.Token);
            if(cancel.IsCancellationRequested || !loaded)return;
            SearchResults.ItemsSource=results;
            SearchResults.SelectedIndex=results.Length==0?-1:0;
            SearchStatus.Text=results.Length==0?(canAdd?"未找到匹配文献。可直接手动收录。":"未找到匹配文献。"):
                results.Length==50?"显示前 50 项匹配，可补充检索词。":$"本地匹配 {results.Length} 篇";
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
        catch(WorkbenchException ex){if(loaded && !cancel.IsCancellationRequested)SearchStatus.Text=WorkspaceModel.Explain(ex.Code);}
        catch(Exception ex) when(ex is IOException or Microsoft.Data.Sqlite.SqliteException)
        {if(loaded && !cancel.IsCancellationRequested)SearchStatus.Text="无法读取本地检索结果，请重试。";}
        finally{if(ReferenceEquals(pending,cancel))pending=null;}
    }
    private async void InputChanged(object s,TextChangedEventArgs e)=>await SearchAsync(true);
    private async void SearchClick(object s,RoutedEventArgs e)=>await SearchAsync(false);
    private async void InputKey(object s,KeyEventArgs e)
    {
        if(e.Key==Key.Enter && !e.IsRepeat){e.Handled=true;await SearchAsync(false);}
        else if(e.Key==Key.Escape){e.Handled=true;Close();}
    }
    private void SelectionChanged(object s,SelectionChangedEventArgs e)=>UpdateActions();
    private void UpdateActions()
    {
        if(OpenPdf==null || Collect==null)return;
        bool enabled=canAct && !busy;
        OpenPdf.IsEnabled=enabled && Paper?.AttachmentId!=null;
        Locate.IsEnabled=enabled && Paper!=null;
        Attach.IsEnabled=enabled && canAdd && Paper!=null;
        Collect.IsEnabled=enabled && canAdd;
        FilterHere.IsEnabled=enabled;
    }
    private void CopySearch(object s,RoutedEventArgs e)
    {
        if(Term=="")return;
        try {Clipboard.SetText(Term);SearchStatus.Text="已复制检索词。仅在原站自行粘贴。";}
        catch(System.Runtime.InteropServices.COMException){SearchStatus.Text="剪贴板暂不可用，请重试。";}
    }
    private async void Choose(LocalSearchAction action)
    {
        if(busy || !canAct || (action==LocalSearchAction.Filter && !FilterHere.IsVisible) ||
            (!canAdd && action is LocalSearchAction.Collect or LocalSearchAction.Attach))return;
        // Capture one immutable action before any asynchronous call. Keep search term and results untouched.
        var term=Term;var paper=Paper;
        busy=true;UpdateActions();
        try {await requested(action,term,paper);}
        catch(WorkbenchException ex){if(loaded)SearchStatus.Text=WorkspaceModel.Explain(ex.Code);}
        catch(Exception ex) when(ex is IOException or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {if(loaded)SearchStatus.Text="操作未完成，请核对当前文献后重试。";}
        finally{busy=false;if(loaded)UpdateActions();}
    }
    private void FilterClick(object s,RoutedEventArgs e)=>Choose(LocalSearchAction.Filter);
    private void CollectSearch(object s,RoutedEventArgs e)=>Choose(LocalSearchAction.Collect);
    private void LocateSearch(object s,RoutedEventArgs e){if(Paper!=null)Choose(LocalSearchAction.Locate);}
    private void AttachSearch(object s,RoutedEventArgs e){if(Paper!=null)Choose(LocalSearchAction.Attach);}
    private void OpenSearch(object s,RoutedEventArgs e){if(Paper?.AttachmentId!=null)Choose(LocalSearchAction.Open);}
    private void DoubleClickResult(object s,MouseButtonEventArgs e)
    {
        if(Paper!=null)Choose(Paper.AttachmentId!=null?LocalSearchAction.Open:LocalSearchAction.Locate);
    }
    private void CloseSearch(object s,RoutedEventArgs e)=>Close();
}
