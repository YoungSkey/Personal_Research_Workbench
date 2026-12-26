namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private string lastLookupTerm="";
    private LocalSearchDialog? localSearch;
    private bool localSearchOpening,searchActionBusy;
    private bool InTrash=>pane==0 && filter=="trash";
    private void LocalSearchClick(object s,RoutedEventArgs e)=>Run(ShowLocalSearchAsync);
    private void UpdateSearchContext()=>localSearch?.SetContext(pane==0 && !InTrash,!InTrash,pane!=3 && protection==null);
    private void CloseLocalSearch()=>localSearch?.Close();

    private async Task ShowLocalSearchAsync()
    {
        if(localSearchOpening || exiting)return;
        localSearchOpening=true;
        try
        {
            string? selected=null;
            if(Reading.IsVisible && Reader.IsVisible && Reader.CoreWebView2!=null)
            {
                // This script only reads the trusted local PDF viewer, not an external website.
                selected=System.Text.Json.JsonSerializer.Deserialize<string>(
                    await Reader.CoreWebView2.ExecuteScriptAsync("(()=>{const t=String(getSelection()).trim().slice(0,1024);document.getElementById('selection').hidden=true;return t})()"));
            }
            if(exiting)return;
            if(localSearch is {} existing)
            {
                if(!string.IsNullOrWhiteSpace(selected) && existing.Term!=selected && !searchActionBusy)
                    existing.SetTerm(selected);
                if(existing.WindowState==WindowState.Minimized)existing.WindowState=WindowState.Normal;
                existing.Activate();
                return;
            }
            string term=!string.IsNullOrWhiteSpace(selected)?selected:
                pane==0 && !InTrash && LibraryQuery!=""?LibraryQuery:lastLookupTerm;
            var dialog=new LocalSearchDialog(library,term,ExecuteSearchActionAsync);
            localSearch=dialog;
            dialog.Closed+=(_,_)=>{
                lastLookupTerm=dialog.Term;
                if(ReferenceEquals(localSearch,dialog))localSearch=null;
            };
            UpdateSearchContext();
            // Deliberately unowned, not Topmost: an ordinary independent window can sit behind the main window.
            dialog.Show();
        }
        finally{localSearchOpening=false;}
    }

    private async Task ExecuteSearchActionAsync(LocalSearchAction action,string term,PaperView? paper)
    {
        if(exiting || searchActionBusy || protection!=null || pane==3 || batchBusy || saving || opening)
            throw new WorkbenchException(Failure.TargetChanged);
        if((action==LocalSearchAction.Filter && pane!=0) ||
            (InTrash && action is LocalSearchAction.Filter or LocalSearchAction.Collect or LocalSearchAction.Attach))
            throw new WorkbenchException(Failure.TargetChanged);
        searchActionBusy=true;
        try
        {
            lastLookupTerm=term;
            if(action==LocalSearchAction.Filter)
            {
                LibraryQuery=term;
                Activate();
                return;
            }
            if(pane!=0)vm.Capture(reader.Position);
            vm.Query=term;
            if(action==LocalSearchAction.Collect)
            {
                Edit(new(term,Source:Site.Local));Activate();TitleEdit.Focus();return;
            }
            if(paper==null)return;
            var current=await library.GetAsync(paper.Id)??throw new WorkbenchException(Failure.TargetChanged);
            // Revalidate the exact result, rather than using whichever main-window item is now selected.
            if(exiting || protection!=null || pane==3 || (InTrash && action==LocalSearchAction.Attach))
                throw new WorkbenchException(Failure.TargetChanged);
            vm.Selected=current;
            if(action==LocalSearchAction.Open)
            {
                if(!ready){SettingsClick(this,new());Activate();return;}
                if(current.AttachmentId==null)throw new WorkbenchException(Failure.TargetChanged);
                Activate();await OpenAsync(current);return;
            }
            await LocateSearchResultAsync(current);
            Activate();
            if(action==LocalSearchAction.Attach)await AttachPaperAsync(current);
        }
        catch(Exception ex)
        {
            var code=ex is WorkbenchException w?w.Code:ex is TimeoutException?Failure.TimedOut:Failure.WriteFailed;
            audit.Record(EventName.Error,code);
            vm.Message=WorkspaceModel.Explain(code);
            throw new WorkbenchException(code);
        }
        finally{searchActionBusy=false;UpdateSearchContext();}
    }

    private async Task LocateSearchResultAsync(PaperView paper)
    {
        // Preserve any captured reading origin while showing the matching local record.
        filter="all";tag=null;stateFilter=null;vm.Scope=null;
        ClearRefinements();LibraryQuery="";
        notes=false;Navigate(0);
        await ReloadCatalogAsync(paper.Id);
        ShowDetails(this,new());
    }
}