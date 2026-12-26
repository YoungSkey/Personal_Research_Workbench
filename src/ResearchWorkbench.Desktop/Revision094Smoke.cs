using System.Windows.Controls;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private async Task Check094Async()
    {
        Width=1440;Height=810;
        var a=vm.Projects.First(p=>p.Name=="扩散模型");
        var b=vm.Projects.First(p=>p.Name=="模型安全");
        var original=(await library.SearchAsync(A)).Single();
        await RememberAsync();
        Navigate(0);SelectFilter("all");await ReloadCatalogAsync(original.Id);
        var direct=Visuals<Button>(ActiveLibraryActions).Where(x=>x.IsVisible).Select(x=>x.Content?.ToString()).ToArray();
        Verify(direct.Contains("导入文献") && direct.Contains("编辑文献信息") &&
            !direct.Contains("手动收录") && !direct.Contains("导入引文") && !direct.Contains("恢复草稿") && !direct.Contains("整理课题和标签"),
            "Library toolbar is unified and single selection exposes edit information");
        await CaptureAsync("094-library");

        async Task ToggleProject(string id,bool value)
        {
            await UntilAsync(()=>Visuals<CheckBox>(CitationProjects).Any(x=>x.DataContext is ProjectChoiceLine p && p.Id==id));
            var box=Visuals<CheckBox>(CitationProjects).Single(x=>x.DataContext is ProjectChoiceLine p && p.Id==id);
            box.IsChecked=value;
            await UntilAsync(()=>vm.CitationProjectIds.Contains(id)==value);
        }

        var start=(await library.GetAsync(original.Id))!;
        LibraryOrganize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(()=>pane==3 && editing!=null);
        Verify(!Reading.IsVisible && vm.Title==start.Title && vm.CitationProjectIds.ToHashSet().SetEquals(start.Projects),
            "Editor loads current citation and all memberships");
        await ToggleProject(a.Id,true);
        await ToggleProject(b.Id,true);
        vm.Authors="094 作者";
        vm.CitationTags="精读；新标签";
        await CaptureAsync("094-edit-existing");
        await SaveAsync();
        var after=(await library.GetAsync(original.Id))!;
        Verify(after.Fields.Authors=="094 作者" && after.Projects.ToHashSet().SetEquals([a.Id,b.Id]) &&
            after.AttachmentId==start.AttachmentId && after.Fields.Note.Contains("第 7 页中引用") &&
            after.Fields.Note.Contains("#新标签") && !after.Fields.Note.Contains("#扩散模型"),
            "One save changes fields, tags and multiple projects while retaining note text and attachment");
        Verify(after.Last==start.Last && pane==0 && SelectedPaper?.Id==after.Id,
            "Edited document remains selected and keeps reading progress");

        ClearBatch(this,new());
        await ImportDroppedAsync([Sample("B/paper.pdf")],a);
        Verify(pane==6 && batch.Count==1 && (await library.SearchAsync(B)).Length==0 &&
            batchProjectIds.SequenceEqual([a.Id]),"Dropped PDF stays in pre-import preview with suggested destination");
        await CaptureAsync("094-import-preview");
        async Task SetBatchProjects()
        {
            await UntilAsync(()=>OwnedWindows.OfType<LibraryDialog>().Any(x=>x.Title=="批量设置课题"));
            var d=OwnedWindows.OfType<LibraryDialog>().Single(x=>x.Title=="批量设置课题");
            await UntilAsync(()=>Visuals<CheckBox>(d.ProjectChecklist).Count()==vm.Projects.Length);
            var box=Visuals<CheckBox>(d.ProjectChecklist).Single(x=>x.DataContext is ProjectChoiceLine p && p.Id==b.Id);
            box.IsChecked=true;
            await CaptureDialogAsync(d,"094-batch-projects");
            d.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        var choose=SetBatchProjects();
        BatchChooseProjects.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await choose;
        Verify(batch.Single().Projects.ToHashSet().SetEquals([a.Id,b.Id]),"Batch destination picker appends a project to the checked row");
        BatchList.SelectedItem=batch.Single();
        ReviseItem(this,new());
        await UntilAsync(()=>pane==3);
        Verify(!Reading.IsVisible && vm.CitationProjectIds.ToHashSet().SetEquals([a.Id,b.Id]) && SaveButton.Content.ToString()=="保存到导入列表",
            "Review selected PDF exposes editable citation and default project choices");
        await ToggleProject(a.Id,false);
        vm.Title="094 核对后导入";vm.Authors="Sample Author";vm.Year="2026";vm.CitationTags="样例；待复现";
        Verify((await library.SearchAsync(vm.Title)).Length==0,"Editing a preview has not yet created a paper");
        await CaptureAsync("094-review-pdf");
        await SaveAsync();
        Verify(pane==6 && batch.Single().Projects.SequenceEqual([b.Id]) && (await library.SearchAsync("094 核对后导入")).Length==0,"Per-item review returns to preview without an early insert");
        await BatchWorkAsync(CommitFilesAsync);
        var imported=(await library.SearchAsync("094 核对后导入")).Single();
        Verify(imported.Fields.Authors=="Sample Author" && imported.Projects.SequenceEqual([b.Id]) && imported.AttachmentId!=null &&
            imported.Fields.Note.Contains("#样例") && File.Exists(Sample("B/paper.pdf")),
            "Confirmed PDF import uses edited fields and explicitly chosen project");
        Verify(batch.Single().Status=="已导入" && pane==6,"Per-item confirmation returns to import list");

        ClearBatch(this,new());
        var ris=Path.GetFullPath(Evidence+"094-sample.ris");
        await File.WriteAllTextAsync(ris,"TY  - JOUR\nTI  - 094 引文甲\nAU  - Chen\nPY  - 2025\nER  -\nTY  - JOUR\nTI  - 094 引文乙\nER  -\n");
        await BatchWorkAsync(ct=>PreviewFilesAsync([ris],ct));
        Verify(batch.Count==2 && (await library.SearchAsync("094 引文甲")).Length==0,
            "RIS uses the same read-only import preview");
        await BatchWorkAsync(CommitFilesAsync);
        var one=(await library.SearchAsync("094 引文甲")).Single();
        var two=(await library.SearchAsync("094 引文乙")).Single();
        Verify(one.AttachmentId==null && two.AttachmentId==null &&
            one.Projects.SequenceEqual([a.Id]) && two.Projects.SequenceEqual([a.Id]),
            "New citation rows inherit the entry scope without the previous batch overrides");

        Navigate(0);SelectFilter("all");await ReloadCatalogAsync(one.Id);
        Local.SelectedItems.Add(Local.Items.Cast<PaperLine>().Single(x=>x.Paper.Id==two.Id));
        Verify(Local.SelectedItems.Count==2 && LibraryOrganize.Content.ToString()=="批量分类","Multiple selection switches editing action to batch classification");
        await CaptureAsync("094-multi-select");
        async Task FillBatch()
        {
            await UntilAsync(()=>OwnedWindows.OfType<LibraryDialog>().Any(x=>x.Title=="批量分类"));
            var d=OwnedWindows.OfType<LibraryDialog>().Single(x=>x.Title=="批量分类");
            d.Operation.SelectedIndex=2;d.Input.Text="批量标签";
            d.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        var fill=FillBatch();LibraryOrganize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await fill;
        await UntilAsync(()=>catalog.Where(x=>x.Id==one.Id || x.Id==two.Id).All(x=>x.Fields.Note.Contains("#批量标签")));
        Verify((await library.GetAsync(one.Id))!.Fields.Note.Contains("#批量标签") &&
            (await library.GetAsync(two.Id))!.Fields.Note.Contains("#批量标签"),"Batch classification preserves and updates both selected documents");
        SelectFilter("missing");
        Verify(Visuals<TextBlock>(MissingNav).Any(x=>x.Text=="待补全文") &&
            Local.Items.Cast<PaperLine>().Any(x=>x.Paper.Id==one.Id) &&
            Local.Items.Cast<PaperLine>().All(x=>x.Paper.AttachmentId==null),"Missing-full-text entry is unchanged and shows only citation-only papers");
        await CaptureAsync("094-missing");

        SelectFilter("all");await ReloadCatalogAsync(imported.Id);
        LibraryOrganize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(()=>pane==3 && editing!=null);
        await ToggleProject(a.Id,true);
        vm.CitationTags="草稿标签";
        await PersistCitationsAsync();
        var draft=(await library.DraftsAsync()).Single(x=>x.Id==citationDraft!.Id);
        BackClick(this,new());
        Verify((await library.GetAsync(imported.Id))!.Projects.SequenceEqual([b.Id]),"Cancelled edit did not change durable membership");
        SettingsClick(this,new());
        await UntilAsync(()=>DraftButton.IsVisible);
        Verify(DraftButton.IsVisible,"Draft recovery remains in settings");
        await RestoreDraftAsync(draft);
        await UntilAsync(()=>pane==3);
        Verify(vm.CitationProjectIds.ToHashSet().SetEquals([a.Id,b.Id]) && vm.CitationTags=="草稿标签",
            "Restoring draft retains multi-project and tag edits");
        BackClick(this,new());
    }
}
