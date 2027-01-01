using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var node=VisualTreeHelper.GetChild(root,i);
            if(node is T t) yield return t;
            foreach(var element in Visuals<T>(node))yield return element;
        }
    }

    internal static async Task CaptureDialogAsync(Window dialog,string name)
    {
        await Task.Delay(350);
        dialog.UpdateLayout();
        var root=dialog.Template.FindName("FrameRoot",dialog) as FrameworkElement??(FrameworkElement)dialog.Content;
        CaptureElement(root,name);
    }

    private static void CaptureElement(FrameworkElement root,string name)
    {
        var bitmap=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
        bitmap.Render(root);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file=File.Create(Evidence+name+".png");
        png.Save(file);
    }

    private async Task CheckOrganizationAsync()
    {
        Width=1440;
        vm.Reset();
        Navigate(0);
        SelectFilter("all");
        await ReloadCatalogAsync();
        string suffix=Keys.New()[..6];
        string doi="10.5555/"+suffix;
        string list=Evidence+"mixed-"+suffix+".ris";
        string first="方法比较 "+suffix;
        string second="方法修订 "+suffix;
        string header=$"TY  - JOUR\nTI  - {first}\nAU  - 王明\nPY  - 2024\nDO  - {doi}\nVL  - 4\nAB  - 自制样例摘要\nER  -\n";
        await File.WriteAllTextAsync(list,header+"TY  - JOUR\nTI  - Another study "+suffix+"\nER  -\n");
        BatchClick(this,new());
        foreach(var previous in batch)previous.Include=false;
        await BatchWorkAsync(ct=>PreviewFilesAsync([list],ct));
        var rows=batch.Where(c=>c.Path==list).ToArray();
        Verify(rows.Length==2 && rows.All(c=>c.Include) && (await library.SearchAsync(first)).Length==0,"Multi-entry preview is read-only");
        await BatchWorkAsync(CommitFilesAsync);
        Verify(batch.Count(c=>c.Path==list && c.Status=="已收录")==2,"Both reviewed RIS entries saved");
        var primary=(await library.SearchAsync(first)).Single();
        string broken=Evidence+"retry-"+suffix+".bib";
        await File.WriteAllTextAsync(broken,"@article{bad,title={unfinished}");
        await BatchWorkAsync(ct=>PreviewFilesAsync([broken],ct));
        var failed=batch.Single(c=>c.Path==broken);
        Verify(failed.Status=="无法导入","Malformed entry isolated");
        await File.WriteAllTextAsync(broken,"@article{ok,title={Fixed "+suffix+"}}");
        await BatchWorkAsync(ct=>RetryItemAsync(failed,ct));
        await BatchWorkAsync(CommitFilesAsync);
        Verify((await library.SearchAsync("Fixed "+suffix)).Length==1 && (await library.SearchAsync(first)).Length==1,"Retry one corrected record without replaying completed records");
        string badPdf=Evidence+"retry-"+suffix+".pdf";
        File.Copy(Sample("broken.pdf"),badPdf);
        await BatchWorkAsync(ct=>PreviewFilesAsync([badPdf],ct));
        var invalid=batch.Single(x=>x.Path==badPdf);
        Verify(invalid.Status=="无法导入","Invalid PDF excluded from batch");
        File.Copy(Sample("B/paper.pdf"),badPdf,true);
        await BatchWorkAsync(ct=>RetryItemAsync(invalid,ct));
        Verify(batch.Single(x=>x.Path==badPdf).Status=="疑似重复" && batch.Count(x=>x.Path==list && x.Status=="已收录")==2,
            "Repaired PDF rechecked as a duplicate without replaying saved citations");
        await CaptureAsync("multi");
        BackClick(this,new());
        Navigate(0);
        await ReloadCatalogAsync(primary.Id);
        EditSelected(this,new());
        await UntilAsync(()=>pane==3 && editing!=null);
        vm.Issue="2";vm.Pages="11–19";vm.Note="第一条笔记 #对比";
        await SaveAsync();
        primary=(await library.GetAsync(primary.Id))!;
        Verify(primary.Fields.Volume=="4" && primary.Fields.Issue=="2" && primary.Fields.Pages=="11–19" &&
            primary.Fields.Abstract=="自制样例摘要" && primary.Fields.Note.Contains("#对比"),"Edit existing paper fields without adding another row");
        var saved=await library.SaveAsync(new(Keys.New(),new(second,"周文",2026,doi,"另一条笔记 #综述"),null,KeepSeparate:true));
        var preview=await library.CompareAsync(primary.Id,saved.PaperId!);
        var dlg=ComparisonDialog(preview);
        dlg.Show();
        await Task.Delay(300);
        var radios=Visuals<RadioButton>(dlg.Fields).ToList();
        Verify(radios.Count==18,"Comparison dialog exposes both choices for nine fields");
        radios[5].IsChecked=true;
        await CaptureDialogAsync(dlg,"compare");
        var choice=Decision(preview,dlg);
        dlg.Close();
        Verify(choice.UseOther.Contains("Year") && (await library.GetAsync(saved.PaperId!))!=null,"Field choice and cancellation preserve both records");
        await library.MergeAsync(choice);
        await SyncChangesAsync(primary.Id);
        var merged=(await library.GetAsync(primary.Id))!;
        Verify(merged.Fields.Year==2026 && merged.Title==first && merged.Fields.Note.Contains("另一条笔记") &&
            (await library.GetAsync(saved.PaperId!))==null,"Confirmed merge retained title, alternate year and both notes");
        var supplemental=(await library.SearchAsync("Fixed "+suffix)).Single();
        Local.UnselectAll();
        foreach(var row in Local.Items.Cast<PaperLine>().Where(row=>row.Paper.Id==merged.Id || row.Paper.Id==supplemental.Id))
            Local.SelectedItems.Add(row);
        Verify(Selection().Length==2,"Extended selection of two papers");
        async Task ApplyTagAsync()
        {
            await UntilAsync(()=>OwnedWindows.OfType<LibraryDialog>().Any(w=>w.IsLoaded));
            var organize=OwnedWindows.OfType<LibraryDialog>().Single(w=>w.IsLoaded);
            try
            {
                organize.Operation.SelectedIndex=2;
                organize.Input.Text="共同阅读";
                await CaptureDialogAsync(organize,"tagging");
                organize.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally {if(organize.IsVisible)organize.Close();}
        }
        var apply=ApplyTagAsync();
        OrganizeClick(this,new());
        await apply;
        await UntilAsync(()=>vm.Message=="已处理 2 篇文献。");
        LibraryQuery="共同阅读";
        await UntilAsync(()=>Local.Items.Count==2);
        Verify(Local.Items.Cast<PaperLine>().All(row=>row.Labels.Contains("共同阅读")),"Batch tag dialog and library query filter both records");
        LibraryQuery="";
        await Task.Delay(230);
        HistoryNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Verify(Local.Items.Count>0 && Local.Items.Cast<PaperLine>().All(row=>row.Started),"History only lists previously read papers");
        MissingNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Verify(Local.Items.Count>0 && Local.Items.Cast<PaperLine>().All(row=>row.Paper.AttachmentId==null),"Missing PDF filter");
        InboxNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Verify(Local.Items.Count>0 && Local.Items.Cast<PaperLine>().All(row=>row.Paper.Projects.Length==0),"Inbox only lists unassigned papers");
        AllNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ApplySort(LibrarySort.Newest);
        var years=Local.Items.Cast<PaperLine>().Select(row=>row.Paper.Fields.Year).ToArray();
        Verify(years.SequenceEqual(years.OrderDescending()),"Sort by descending year with missing years last");
        ApplySort(LibrarySort.Title);
        var titles=Local.Items.Cast<PaperLine>().Select(row=>row.Paper.Title).ToArray();
        Verify(titles.SequenceEqual(titles.Order(StringComparer.CurrentCultureIgnoreCase)),"Sort by title");
        ApplySort(LibrarySort.Default);
        merged=(await library.GetAsync(primary.Id))!;
        var project=await library.CreateProjectAsync("阅读组 "+suffix);
        var child=await library.CreateProjectAsync("第二章",project.Id);
        vm.Projects=await library.ProjectsAsync();
        await library.OrganizeAsync([merged.Review],child.Id,false,"核对");
        SelectFilter("project",child);
        await ReloadCatalogAsync(merged.Id);
        Verify(SelectedPaper?.Id==merged.Id && SelectedPaper.Fields.Note.Contains("#核对"),"Child project and tagging visible in library");
        SelectFilter("tag",label:"核对");
        Verify(SelectedPaper?.Id==merged.Id,"Tag filter returns edited paper");
        await CaptureAsync("organized");
        await library.SetTrashedAsync(merged.Id,SelectedPaper!.Revision,true);
        SelectFilter("trash");
        await ReloadCatalogAsync(merged.Id);
        Verify(SelectedPaper?.Id==merged.Id && SelectedPaper.Deleted!=null,"Trash retains metadata and revision");
        await ChangeTrashAsync();
        Verify((await library.GetAsync(merged.Id))!.Projects.Contains(child.Id),"Restore from trash retained membership");
        SelectFilter("all");
        await ReloadCatalogAsync();
        var original=vm.Current!;
        var position=reader.Position;
        var p=(await library.GetAsync(merged.Id))!;
        foreach(string path in new[]{"B/paper.pdf","Final/paper.pdf"})
        {
            var target=new Target(p.Id,p.Revision,null);
            var job=await library.AcceptAsync(new(Keys.New(),target,Site.Local),library.Import(Sample(path)),validator.InspectAsync,default);
            if(job.State==Stage.Pending)job=await library.ConfirmAsync(Keys.New(),job.Id,target,validator.InspectAsync,default);
            Verify(job.State==Stage.Complete,"PDF.js attachment validated for "+path);
            p=(await library.GetAsync(p.Id))!;
        }
        var versions=await library.VersionsAsync(p.Id);
        var early=versions.Single(v=>v.Default);
        var final=versions.Single(v=>!v.Default);
        await library.OrganizeAsync([p.Review],project.Id,false);
        p=(await library.GetAsync(p.Id))!;
        await library.SetVersionAsync(p.Review,early.Id,"Preprint","Main",true);
        p=(await library.GetAsync(p.Id))!;
        await OpenVersionAsync(p,early with {Label="Preprint"},new(7,1.25));
        await CheckMarksAsync(p);
        p=(await library.GetAsync(p.Id))!;
        excerpt=(p.Id,reader.Position,"来自预印本第七页的摘录",early.Id);
        await RememberAsync();
        versions=await library.VersionsAsync(p.Id);
        var versionDialog=VersionDialog(p,versions);
        versionDialog.Show();
        versionDialog.Choice.SelectedIndex=Array.FindIndex(versions,x=>x.Id==final.Id);
        versionDialog.Operation.SelectedIndex=4;
        Verify(!versionDialog.Toggle.IsEnabled && versionDialog.Toggle.IsChecked==false,"Supplement cannot be made the default");
        versionDialog.Operation.SelectedIndex=3;
        versionDialog.Toggle.IsChecked=true;
        Verify(versionDialog.Toggle.IsEnabled && versionDialog.Confirm.IsEnabled,"Published version can be marked as default");
        await CaptureDialogAsync(versionDialog,"versions");
        versionDialog.Close();
        await library.SetVersionAsync(p.Review,final.Id,"Published","Main",true);
        await SyncChangesAsync(p.Id);
        Verify(vm.Current?.AttachmentId==early.Id && (await library.GetAsync(p.Id))!.AttachmentId==final.Id,"Changing default does not retarget the active reader");
        p=(await library.GetAsync(p.Id))!;
        await library.OrganizeAsync([p.Review],project.Id,true);
        p=(await library.GetAsync(p.Id))!;
        Verify(p.Projects.SequenceEqual([child.Id]) && p.AttachmentCount==2,"Removing one project retains both versions in the other");
        await SyncChangesAsync(p.Id);
        await OpenVersionAsync(p,final with {Label="Published"});
        ShowNotes(this,new());
        Verify(Excerpt.IsVisible && editorId==p.Id,"Excerpt is present after changing versions");
        ExcerptPage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(()=>!opening && reader.Active==early.Id && reader.Position.Page==7);
        Verify(VersionLabel.Text=="预印本" && (await library.GetAsync(p.Id))!.AttachmentId==final.Id &&
            reader.Position.Scale==1.25,"Excerpt returns to the preprint page 7 and keeps published default");
        await CaptureAsync("excerpt");
        await OpenAsync(original,position);
        vm.Reset();
    }
}
