using System.Windows.Controls;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private async Task Check092Async()
    {
        await FlushNotesAsync();
        Navigate(0);
        Width=1440;Height=810;
        SelectFilter("all");
        await ReloadCatalogAsync();
        var project=vm.Projects.First(p=>p.ParentId==null);
        var original=(await library.SearchAsync(A)).Single();
        var other=catalog.First(p=>p.Id!=original.Id);

        lastLookupTerm=A;
        await ShowLocalSearchAsync();
        var dialog=localSearch!;
        await UntilAsync(()=>dialog.SearchResults.Items.Count>0);
        Verify(dialog.IsVisible && dialog.Owner==null && !dialog.Topmost && dialog.ShowInTaskbar && IsEnabled,
            "Search is an independent nonmodal window and main remains enabled");
        var result=dialog.Paper!;
        Verify(result.Id==original.Id,"Modeless search matches original sample");
        dialog.WindowState=WindowState.Minimized;
        await ShowLocalSearchAsync();
        Verify(ReferenceEquals(localSearch,dialog) && dialog.WindowState==WindowState.Normal && dialog.Term==A,
            "Repeat search restores existing window without resetting term");
        SelectFilter("project",project);
        SelectFilter("all");
        await ReloadCatalogAsync(other.Id);
        Verify(dialog.IsVisible && dialog.Term==A && dialog.Paper?.Id==original.Id && SelectedPaper?.Id==other.Id,
            "Main library navigation and selection do not change search results");
        dialog.Locate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(()=>!searchActionBusy && SelectedPaper?.Id==original.Id);
        Verify(dialog.IsVisible && ReferenceEquals(localSearch,dialog) && dialog.Paper?.Id==original.Id &&
            Details.IsVisible,"Locate uses clicked result and keeps search window open");
        await CaptureDialogAsync(dialog,"092-search");
        dialog.FilterHere.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(()=>LibraryQuery==A && Local.Items.Count==1);
        Verify(dialog.IsVisible && dialog.Term==A,"Applying ordinary library filter leaves window open");
        LibraryQuery="";
        await ReloadCatalogAsync(other.Id);
        if(ready)
        {
            dialog.OpenPdf.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(()=>!searchActionBusy && pane==1 && vm.Current?.Id==original.Id);
            Verify(dialog.IsVisible && dialog.Paper?.Id==original.Id && !dialog.FilterHere.IsVisible &&
                Reader.IsVisible,"Open PDF preserves search and updates current-view action context");
            await CaptureAsync("092-reading");
        }
        Navigate(0);SelectFilter("all");
        await ReloadCatalogAsync();
        dialog.Collect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(()=>pane==3);
        Verify(dialog.IsVisible && vm.Title==A && !dialog.Collect.IsEnabled,
            "Manual collection retains window and will not overwrite an active citation editor");
        BackClick(this,new());
        await UntilAsync(()=>pane!=3);
        Navigate(0);SelectFilter("all");

        async Task<PaperView> MakeTrash(string title)
        {
            var saved=await library.SaveAsync(new(Keys.New(),new(title,Note:"0.9.2 只读测试"),project.Id));
            var record=(await library.GetAsync(saved.PaperId!))!;
            await library.SetTrashedAsync(record.Id,record.Revision,true);
            return record;
        }
        var recover=await MakeTrash("0.9.2 recover sample");
        var purge=await MakeTrash("0.9.2 purge sample");
        SelectFilter("trash");
        await ReloadCatalogAsync(recover.Id);
        UpdateLayout();
        Verify(InTrash && TrashActions.IsVisible && !ActiveLibraryActions.IsVisible &&
            LibraryRestore.IsVisible && LibraryPurge.IsVisible && LibraryRestore.IsEnabled && LibraryPurge.IsEnabled,
            "Trash shows only restore and permanent removal controls");
        Verify(!FilterButton.IsVisible && !CompactNotes.IsVisible && !NoteTab.IsVisible && !InspectorBrowser.IsVisible &&
            !ManageBar.IsVisible && !ExtraFile.IsVisible && !MainAction.IsVisible &&
            !ReadState.IsVisible && ReadStateView.IsVisible && DetailNote.Text=="0.9.2 只读测试",
            "Trash detail is read-only with no edit or collection controls");
        Verify(dialog.IsVisible && !dialog.FilterHere.IsVisible && !dialog.Collect.IsVisible && !dialog.Attach.IsVisible,
            "Open search updates context when entering trash");
        var count=(await library.ListAsync(false)).Length;
        BatchClick(this,new());CollectClick(this,new());CitationClick(this,new());RecoverDraft(this,new());
        await ImportDroppedAsync([Sample("A/paper.pdf")],null);
        LibraryQuery="no matches";FilterOptions(FilterButton,new());
        Verify(InTrash && LibraryQuery=="" && Local.Items.Count==2 &&
            (await library.ListAsync(false)).Length==count,"Trash guards add, import, drag-in and filter entry points");
        foreach(var theme in new[]{0,1})
        {
            App.ApplyAppearance(theme);
            await CaptureAsync("092-trash-theme-"+theme);
        }
        App.ApplyAppearance(0);
        Width=800;Height=500;UpdateLayout();
        Verify(TrashActions.IsVisible && !ActiveLibraryActions.IsVisible && !CompactNotes.IsVisible,
            "Narrow trash keeps only the two action types");
        ShowDetails(this,new());
        Verify(Details.IsVisible && !ManageBar.IsVisible && !ReadState.IsVisible && !MainAction.IsVisible,
            "Narrow detail remains read-only");
        Width=1440;Height=810;Navigate(0);await ReloadCatalogAsync(recover.Id);
        LibraryRestore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(()=>Local.Items.Cast<PaperLine>().All(p=>p.Paper.Id!=recover.Id));
        Verify((await library.GetAsync(recover.Id))?.Projects.Contains(project.Id)==true,
            "Restore action returns exact sample to original project");
        await ReloadCatalogAsync(purge.Id);
        Verify(LibraryPurge.IsEnabled && SelectedPaper?.Id==purge.Id,"Permanent removal targets selected deleted record");
        // Preserve the production two-step confirmation code; verify its existing data operation on the sample only.
        var deleted=(await library.ListAsync(true)).Single(p=>p.Id==purge.Id);
        await library.PurgeAsync(await library.PlanRemovalAsync(deleted.Review));
        await ReloadCatalogAsync();
        Verify(TrashActions.IsVisible && !LibraryRestore.IsEnabled && !LibraryPurge.IsEnabled &&
            Local.Items.Count==0,"Empty trash disables both actions after sample removal");
        JobsClick(this,new());
        await UntilAsync(()=>TaskPane.IsVisible);
        Verify(TaskCleanup.IsVisible && !TrashActions.IsVisible,"Retry file cleanup now lives in task center");
        TaskCleanup.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(()=>TaskCleanup.IsEnabled && TaskCleanupReport.Text.Contains("待清理文件"));
        Verify(TaskCleanupReport.Text.Contains("待清理文件"),"Task center cleanup runs and reports pending file count");
        await CaptureAsync("092-tasks");
        Navigate(0);SelectFilter("all");await ReloadCatalogAsync();
        Verify(ActiveLibraryActions.IsVisible && !TrashActions.IsVisible && FilterButton.IsVisible &&
            dialog.FilterHere.IsVisible && dialog.Collect.IsVisible && dialog.Attach.IsVisible,
            "Normal library and search actions return when leaving trash");
        dialog.Close();
        Verify(localSearch==null && IsEnabled,"Closing search leaves main window active");
        await ShowLocalSearchAsync();
        Verify(localSearch!=null && !ReferenceEquals(localSearch,dialog),"Search can be reopened after closing");
        // SmokeAsync closes the main window while the modeless search remains open.
    }
}