using System.Windows.Controls;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private async Task Check095Async()
    {
        Width=1440;Height=810;
        var a=vm.Projects.Single(p=>p.Name=="扩散模型");
        var b=vm.Projects.Single(p=>p.Name=="模型安全");
        var original=(await library.SearchAsync(A)).Single();
        await OpenAsync(original,new(7,1.25));
        await RememberAsync();
        var position=reader.Position;
        var attachment=reader.Active;
        Navigate(0);SelectFilter("all");await ReloadCatalogAsync(original.Id);
        UpdateLayout();
        Verify(LibraryPanel.IsVisible && Details.IsVisible && !InspectorTabs.IsVisible && !Notes.IsVisible &&
            DetailNote.Text.Contains("第 7 页中引用") &&
            !Visuals<Button>(ActiveLibraryActions).Any(x=>x.IsVisible && x.Content?.ToString()=="手动收录"),
            "Library has only detail with read-only note summary and unified import");
        await CaptureAsync("095-library");

        var second=Local.Items.Cast<PaperLine>().First(r=>r.Paper.Id!=original.Id);
        Local.SelectedItems.Add(second);
        var selected=Local.SelectedItems.Cast<PaperLine>().Select(r=>r.Paper.Id).ToArray();
        ShowSide(this,new());
        UpdateLayout();
        Verify(LibraryBrowserVisible && LibraryPanel.IsVisible && BrowserPane.IsVisible && RightSplit.IsVisible &&
            !Inspector.IsVisible && !Reading.IsVisible && !Expand.IsVisible &&
            selected.ToHashSet().SetEquals(Local.SelectedItems.Cast<PaperLine>().Select(r=>r.Paper.Id)) &&
            vm.Origin?.Original==null && reader.Active==attachment && reader.Position==position,
            "Opening library browser preserves selection and inactive PDF position");
        Providers.SelectedValue=Site.Fixture;
        await OpenHomeAsync();
        await UntilAsync(()=>Browser is {Result:"已打开"});
        var browser=Browser;
        string address=browser!.Address;
        Local.SelectedItems.Clear();
        Local.SelectedItem=second;
        Verify(LibraryBrowserVisible && BrowserPane.IsVisible && Browser==browser && Browser.Address==address,
            "Selecting another paper leaves the browser and address unchanged");
        await CaptureAsync("095-library-browser");
        await ReturnAsync();
        Verify(pane==0 && !LibraryBrowserVisible && Details.IsVisible && SelectedPaper?.Id==second.Paper.Id &&
            !Reading.IsVisible && reader.Active==attachment && reader.Position==position,
            "Closing browser shows newly selected paper details without opening the previous PDF");
        ShowSide(this,new());
        Verify(Browser==browser && Browser.Address==address,"Reopening preserves the same web session");
        Width=800;UpdateLayout();
        Verify(LibraryPanel.IsVisible && BrowserPane.IsVisible && !Reading.IsVisible,"Library browser stays in library at 800 DIP");
        Width=1440;UpdateLayout();
        await ReturnAsync();
        SelectFilter("project",b);
        Verify(SelectedPaper==null,"Empty project has no selected paper");
        ShowSide(this,new());
        Verify(LibraryBrowserVisible && BrowserPane.IsVisible && !Reading.IsVisible,"Browser works without a selected paper");
        await ReturnAsync();
        await OpenAsync(original,position);
        ShowNotes(this,new());
        Verify(InspectorTabs.IsVisible && Notes.IsVisible && RecoverNoteDraft.IsVisible &&
            !Visuals<Button>(Notes).Any(x=>x.Content?.ToString() is "区域批注" or "旋转" or "草稿") &&
            !Visuals<Button>(ReaderTools).Any(x=>x.ToolTip?.ToString() is "笔记与批注" or "浏览器"),
            "Reading notes keep draft recovery and reading toolbar has no duplicated notes/browser commands");
        await CaptureAsync("095-reading-tools");

        Navigate(0);SelectFilter("project",a);
        ClearBatch(this,new());
        BatchClick(this,new());
        var source=Sample("B/paper.pdf");
        var bytes=await File.ReadAllBytesAsync(source);
        await BatchWorkAsync(ct=>PreviewFilesAsync([source],ct));
        const string titleOne="Differential Geometry Study";
        const string titleTwo="Bayesian Classification Review";
        const string manualTitle="Manual Quantum Reference";
        const string pdfTitle="095 Corrected PDF Citation";
        await BatchWorkAsync(ct=>PreviewCitationsAsync("paste:"+Keys.New(),
            $"TY  - JOUR\nTI  - {titleOne}\nER  -\nTY  - JOUR\nTI  - {titleTwo}\nER  -\n",ct));
        Verify(batch.Count==3 && batch.All(c=>c.Projects.SequenceEqual([a.Id])),"Each new preview row starts with independent default membership");
        async Task ChooseProjects(params string[] ids)
        {
            await UntilAsync(()=>Visuals<CheckBox>(CitationProjects).Count()==vm.Projects.Length);
            foreach(var checkbox in Visuals<CheckBox>(CitationProjects))
                if(checkbox.DataContext is ProjectChoiceLine p)checkbox.IsChecked=ids.Contains(p.Id);
            await UntilAsync(()=>vm.CitationProjectIds.ToHashSet().SetEquals(ids));
        }
        BatchList.SelectedItem=batch.Single(c=>c.Pdf);
        ReviseItem(this,new());
        await ChooseProjects(b.Id);
        vm.Title=pdfTitle;vm.Authors="Verified Author";vm.Year="2026";vm.CitationTags="独立课题；精读";
        await SaveAsync();
        Verify(pane==6 && batch.Single(c=>c.Pdf).Projects.SequenceEqual([b.Id]) &&
            (await library.SearchAsync(pdfTitle)).Length==0 && batch.Single(c=>c.Pdf).Tags.Contains("独立课题"),
            "Saving edited PDF returns to preview with its own membership and tags, no early write");
        CollectClick(this,new());
        await ChooseProjects();
        vm.Title=manualTitle;vm.Authors="Manual Author";
        await SaveAsync();
        Verify(pane==6 && batch.Count==4 && batch.Single(c=>c.Title==manualTitle).Projects.Length==0 &&
            (await library.SearchAsync(manualTitle)).Length==0,"Manual collection creates a staged citation-only row");
        BatchList.SelectedItem=batch.Single(c=>c.Title==titleTwo);
        ReviseItem(this,new());vm.Title="Cancelled Edit";
        await ChooseProjects(b.Id);BackClick(this,new());
        Verify(batch.Any(c=>c.Title==titleTwo && c.Projects.SequenceEqual([a.Id])) && !batch.Any(c=>c.Title=="Cancelled Edit"),
            "Cancelling item edit leaves the row unchanged");

        async Task ApplyBatchProjects(int mode,string[] ids)
        {
            var fill=Dispatcher.InvokeAsync(async ()=>{
                await UntilAsync(()=>OwnedWindows.OfType<LibraryDialog>().Any(d=>d.Title=="批量设置课题"));
                var d=OwnedWindows.OfType<LibraryDialog>().Single(d=>d.Title=="批量设置课题");
                d.Choice.SelectedIndex=mode;
                await UntilAsync(()=>Visuals<CheckBox>(d.ProjectChecklist).Count()==vm.Projects.Length);
                foreach(var box in Visuals<CheckBox>(d.ProjectChecklist))
                    if(box.DataContext is ProjectChoiceLine p)box.IsChecked=ids.Contains(p.Id);
                d.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }).Task.Unwrap();
            ChooseBatchProjects(this,new());
            await fill;
        }
        foreach(var row in batch)row.Include=row.Title==titleOne;
        await ApplyBatchProjects(0,[b.Id]);
        Verify(batch.Single(c=>c.Title==titleOne).Projects.ToHashSet().SetEquals([a.Id,b.Id]) &&
            batch.Single(c=>c.Title==titleTwo).Projects.SequenceEqual([a.Id]) &&
            batch.Single(c=>c.Title==manualTitle).Projects.Length==0,
            "Append affects only checked item and preserves its previous membership");
        foreach(var row in batch)row.Include=row.Title==titleTwo;
        await ApplyBatchProjects(1,[]);
        Verify(batch.Single(c=>c.Title==titleTwo).Projects.Length==0 &&
            batch.Single(c=>c.Title==titleOne).Projects.ToHashSet().SetEquals([a.Id,b.Id]) &&
            batch.Single(c=>c.Pdf).Projects.SequenceEqual([b.Id]),
            "Replace with no projects affects only selected item");
        foreach(var row in batch)row.Include=row.Title!=titleTwo;
        UpdateLayout();await CaptureAsync("095-import-preview");
        await BatchWorkAsync(CommitFilesAsync);
        var pdf=(await library.SearchAsync(pdfTitle)).Single();
        var one=(await library.SearchAsync(titleOne)).Single();
        var manual=(await library.SearchAsync(manualTitle)).Single();
        Verify(pdf.AttachmentId!=null && pdf.Projects.SequenceEqual([b.Id]) && pdf.Fields.Authors=="Verified Author" &&
            pdf.Fields.Note.Contains("#独立课题") && Enumerable.SequenceEqual(bytes,await File.ReadAllBytesAsync(source)),
            "Final confirmation archives the reviewed PDF bytes with independently edited metadata");
        Verify(one.Projects.ToHashSet().SetEquals([a.Id,b.Id]) && one.AttachmentId==null &&
            manual.Projects.Length==0 && manual.AttachmentId==null && (await library.SearchAsync(titleTwo)).Length==0,
            "Final confirmation saves checked rows only, preserving distinct memberships");
        batch.Single(c=>c.Title==titleTwo).Include=true;
        await BatchWorkAsync(CommitFilesAsync);
        Verify((await library.SearchAsync(titleTwo)).Single().Projects.Length==0 &&
            batch.All(c=>c.PaperId!=null),"Remaining row imports independently without replaying completed rows");
        ClearBatch(this,new());

        var prior=(await library.GetAsync(original.Id))!;
        CollectClick(this,new());vm.Title=original.Title;
        await ChooseProjects(b.Id);
        await SaveAsync();
        Verify(pane==3 && Duplicate.IsVisible && batch.Count==0,"Manual duplicate asks for explicit resolution before staging");
        await SaveAsync(reuse:true);
        Verify(pane==6 && batch.Single().Reuse?.Id==original.Id &&
            (await library.GetAsync(original.Id))!.Revision==prior.Revision,"Choosing reuse stages a captured record without changing it");
        await BatchWorkAsync(CommitFilesAsync);
        var reused=(await library.GetAsync(original.Id))!;
        Verify(reused.Projects.Contains(b.Id) && reused.Fields.Note==prior.Fields.Note &&
            reused.AttachmentId==prior.AttachmentId && (await library.SearchAsync(A)).Length==1,
            "Confirmed reuse only appends membership and protects existing notes and attachment");
        ClearBatch(this,new());
        string changed=Path.GetFullPath(Evidence+"095-changed.pdf");
        await File.WriteAllBytesAsync(changed,bytes);
        await BatchWorkAsync(ct=>PreviewFilesAsync([changed],ct));
        await File.AppendAllTextAsync(changed,"\nChanged after preview");
        var modified=await File.ReadAllBytesAsync(changed);
        await BatchWorkAsync(CommitFilesAsync);
        Verify(batch.Single().Status=="仅存题录" && (await library.GetAsync(batch.Single().PaperId!))?.AttachmentId==null &&
            Enumerable.SequenceEqual(modified,await File.ReadAllBytesAsync(changed)),"Changed source is never archived or altered by final confirmation");
        ClearBatch(this,new());
        CollectClick(this,new());vm.Title="Pending Draft Reference";await ChooseProjects(b.Id);
        await PersistCitationsAsync();
        var draft=(await library.DraftsAsync()).Single(x=>x.Id==citationDraft!.Id);
        BackClick(this,new());SettingsClick(this,new());
        await RestoreDraftAsync(draft);await SaveAsync();
        Verify(pane==6 && batch.Single().Title=="Pending Draft Reference" && batch.Single().Projects.SequenceEqual([b.Id]) &&
            (await library.SearchAsync("Pending Draft Reference")).Length==0,"Restoring an import draft still stages the citation without creating a paper");
        ClearBatch(this,new());
        Navigate(0);SelectFilter("all");await ReloadCatalogAsync(pdf.Id);
        App.ApplyAppearance(2);await CaptureAsync("095-dark-details");
        App.ApplyAppearance(0);
    }
}
