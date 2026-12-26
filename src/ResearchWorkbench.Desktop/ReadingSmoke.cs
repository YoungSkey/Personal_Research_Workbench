using System.Diagnostics;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private const string SampleComment="空间权重示例";
    private async Task CheckMarksAsync(PaperView paper)
    {
        string result=await Reader.CoreWebView2.ExecuteScriptAsync("""
            (()=>{
                const t=[...document.querySelectorAll('.textLayer span')].find(s=>s.textContent.trim().length>2);
                if(!t)return false;
                let r=new Range();r.selectNodeContents(t);getSelection().removeAllRanges();getSelection().addRange(r);
                document.querySelector('[data-action=mark]').click();return true;
            })()
            """);
        Verify(result=="true","PDF text selected for a permanent highlight");
        await UntilAsync(()=>MarkList.Items.Count==1 && MarkPanel.IsVisible);
        var mark=(Annotation)MarkList.Items[0];
        Verify(mark.AttachmentId==reader.Active && mark.PageNo==7 && mark.Quote!="","Highlight captured in PDF coordinates");
        await library.ChangeAnnotationAsync(mark,SampleComment,"Gold");
        await LoadMarksAsync(paper.Id);
        await LinkMarkAsync((Annotation)MarkList.Items[0]);
        Verify((await library.GetAsync(paper.Id))!.Fields.Note.Contains(SampleComment),"Highlight linked to note");
        await OpenAsync(vm.Current,new(7,1.5,Rotation:90));
        await CheckPaintAsync(1);
        Verify(reader.Position.Rotation==90,"Highlight survives rotation and scaling");
        AreaClick(this,new());
        var confirm=ConfirmAreaAsync();
        await Reader.CoreWebView2.ExecuteScriptAsync("""
            (()=>{
                const el=document.getElementById("area"), b=el.getBoundingClientRect();
                for(const [type,x,y] of [["pointerdown",.28,.3],["pointermove",.5,.38],["pointerup",.5,.38]])
                    el.dispatchEvent(new PointerEvent(type,{clientX:b.left+x*b.width,clientY:b.top+y*b.height,button:0}));
            })()
            """);
        await confirm;
        await UntilAsync(()=>MarkList.Items.Count==2);
        await CheckPaintAsync(2);
        Verify(MarkList.Items.Cast<Annotation>().Any(m=>m.Kind=="Area" && m.Rotation==90),"Area mark saved on rotated page");
        await OpenAsync(vm.Current,new(7,1.25));
        await CheckPaintAsync(2);
        Verify(true,"Both original PDF regions render after rotating back");
        await CaptureAsync("annotations");
        await ReloadCatalogAsync(paper.Id);
    }
    private async Task ConfirmAreaAsync()
    {
        await WaitForReaderAsync("document.querySelector('#bookmark-editor').open && !document.querySelector('#bookmark-editor .save').disabled");
        await Reader.CoreWebView2.ExecuteScriptAsync("""
            (()=>{const e=document.querySelector('#bookmark-editor textarea');e.value='区域对照样例';e.dispatchEvent(new Event('input'));
                const color=document.querySelector('#bookmark-editor select');color.value='Mint';color.dispatchEvent(new Event('change'));
                document.querySelector('#bookmark-editor .save').click();})()
            """);
        await WaitForReaderAsync("!document.querySelector('#bookmark-editor').open");
    }
    private async Task CheckPaintAsync(int count)
    {
        for(int n=0;n<50;n++)
        {
            string actual=await Reader.CoreWebView2.ExecuteScriptAsync(
                "new Set([...document.querySelectorAll('#marks [data-mark]')].filter(n=>n.offsetWidth>0&&n.offsetHeight>0).map(n=>n.dataset.mark)).size");
            if(actual==count.ToString())return;
            await Task.Delay(50);
        }
        throw new InvalidOperationException("PDF overlay count");
    }
    private async Task CheckReadingToolsAsync()
    {
        var original=vm.Current!;
        var pos=reader.Position;
        Navigate(0);
        SelectFilter("all");
        await ReloadCatalogAsync();
        LibraryQuery="区域对照样例";
        await UntilAsync(()=>Local.Items.Count==1 && queryCancel==null);
        Verify(SelectedPaper?.HitField=="摘录 / 评论","Library indicates the matched annotation field");
        string id=SelectedPaper!.Id;
        await CaptureAsync("search");
        LibraryQuery="";
        await UntilAsync(()=>queryCancel==null);
        var before=await library.SearchAsync("区域对照样例");
        int count=await library.RebuildSearchAsync();
        Verify(count==catalog.Length && before.Single().Id==id && (await library.SearchAsync("区域对照样例")).Single().Id==id,
            "Full reindex preserves annotation results");
        var ids=new[]{original.Id,id};
        foreach(string format in new[]{"BibTeX","RIS"})
        {
            var plan=await library.PrepareExportAsync(ids,format);
            if(format=="BibTeX"){
                var preview=ExportDialog(plan);
                preview.Show();
                await CaptureDialogAsync(preview,"export");
                preview.Close();
            }
            var path=Path.GetFullPath(Evidence+Keys.New()+(format=="RIS"?".ris":".bib"));
            await library.ExportAsync(plan,path,false);
            var entries=library.ParseEntries(await File.ReadAllTextAsync(path),Site.Local);
            Verify(entries.Length==2 && entries.All(r=>r.Fields!=null && r.Fields.Note=="") && !plan.Text.Contains(SampleComment),
                format+" offline export excludes private text and parses back");
        }
        await CheckImageAndConflictAsync();
        Edit(new("离线校对"));
        vm.Title="用于恢复的未提交题录";
        vm.Year="2024";
        await PersistCitationsAsync();
        Verify((await library.DraftsAsync()).Any(x=>x.Id==citationDraft?.Id) &&
            (await library.SearchAsync(vm.Title)).Length==0,"Citation draft stays outside library results");
        File.WriteAllText(Evidence+"draft-id.txt",citationDraft!.Id);
        vm.Reset();
        await OpenAsync(original,pos);
    }
    private async Task CheckImageAndConflictAsync()
    {
        var item=await library.SaveAsync(new(Keys.New(),new("图像版样例 "+Keys.New()[..6]),null));
        var target=new Target(item.PaperId!,1,null);
        var job=await library.AcceptAsync(new(Keys.New(),target,Site.Local),library.Import(Sample("E/paper.pdf")),validator.InspectAsync,default);
        if(job.State==Stage.Pending)job=await library.ConfirmAsync(Keys.New(),job.Id,target,validator.InspectAsync,default);
        Verify(job.State==Stage.Complete,"Image-only fixture accepted");
        var image=(await library.GetAsync(target.PaperId))!;
        await ReloadCatalogAsync();
        await OpenAsync(image);
        Verify(!reader.HasText && vm.Message.Contains("区域批注"),"Image-only page explains missing text layer");
        ShowNotes(this,new());
        AreaClick(this,new());
        var confirm=ConfirmAreaAsync();
        await Reader.CoreWebView2.ExecuteScriptAsync("""
            (()=>{
                const el=document.getElementById("area"), b=el.getBoundingClientRect();
                for(const [type,x,y] of [["pointerdown",.1,.1],["pointerup",.6,.3]])
                    el.dispatchEvent(new PointerEvent(type,{clientX:b.left+x*b.width,clientY:b.top+y*b.height,button:0}));
            })()
            """);
        await confirm;
        await UntilAsync(()=>MarkList.Items.Count==1 && ((Annotation)MarkList.Items[0]).PaperId==image.Id);
        await CheckPaintAsync(1);
        Verify(((Annotation)MarkList.Items[0]).Quote=="","Scan accepts an area annotation with no text");
        await CaptureAsync("scan");
        NoteEditor.Text="来自未提交的草稿";
        ++change;
        await RememberDraftsAsync();
        await library.UpdateReadingAsync(image.Id,"","另一处已保存","Read");
        try{await FlushNotesAsync();Verify(false,"Expected a note conflict");}
        catch(WorkbenchException ex) when(ex.Code==Failure.RevisionConflict)
        {
            Verify((await library.GetAsync(image.Id))!.Fields.Note=="另一处已保存" && NoteEditor.Text=="来自未提交的草稿",
                "Conflict preserves editor and stored text independently");
        }
        File.WriteAllText(Evidence+"note-id.txt",noteDrafts[image.Id].Id);
        // Simulate loss of all volatile editor state. The draft remains in SQLite for the offline run.
        edits.Remove(image.Id);
        noteDrafts.Remove(image.Id);
        await ReloadCatalogAsync();
    }
    private async Task ResolveConflictDialogAsync()
    {
        await UntilAsync(()=>OwnedWindows.OfType<LibraryDialog>().Any(x=>x.Title=="核对笔记冲突"));
        var dialog=OwnedWindows.OfType<LibraryDialog>().Single(x=>x.Title=="核对笔记冲突");
        await CaptureDialogAsync(dialog,"conflict");
        dialog.Alternative.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private async Task CheckOfflineMarksAsync()
    {
        var pending=(await library.DraftsAsync()).Single(x=>x.Id==File.ReadAllText(Evidence+"note-id.txt"));
        var compare=ResolveConflictDialogAsync();
        await RestoreDraftAsync(pending);
        await compare;
        var resolved=(await library.GetAsync(pending.PaperId!))!.Fields.Note;
        Verify(resolved.Contains("另一处已保存") && resolved.Contains("来自未提交的草稿") &&
            !(await library.DraftsAsync()).Any(x=>x.Id==pending.Id),"Offline draft comparison and explicit append preserve both copies");
        var paper=(await library.SearchAsync(SampleComment)).Single();
        var annotations=await library.AnnotationsAsync(paper.Id);
        var early=annotations.Single(x=>x.Kind=="Text");
        Verify(early.Links==1 && early.AttachmentId!=paper.AttachmentId && annotations.Length==2,
            "Restored note link points to the preprint, not the published default");
        await OpenAsync(paper);
        await CheckPaintAsync(0);
        ShowNotes(this,new());
        await JumpMarkAsync(early);
        await CheckPaintAsync(2);
        Verify(reader.Position.Page==7 && reader.Position.Scale==1.25 && reader.Active==early.AttachmentId &&
            (await library.GetAsync(paper.Id))!.AttachmentId==paper.AttachmentId,"Offline jump to preprint page 7 after switching and restoring library");
        await CaptureAsync("offline-mark");
        var draft=(await library.DraftsAsync()).Single(x=>x.Id==File.ReadAllText(Evidence+"draft-id.txt"));
        await RestoreDraftAsync(draft);
        Verify(vm.Title=="用于恢复的未提交题录" && vm.Year=="2024" && EditorPane.IsVisible,"Unsubmitted citation reopened offline");
        await CaptureAsync("draft");
        vm.Reset();
        Navigate(0);
    }

    private async Task MeasureSearchAsync()
    {
        Width=1440; Height=810;
        Navigate(0);SelectFilter("all");
        Verify(catalog.Length==10000 && Local.Items.Count==50,"10,000 records, first result page limited to 50");
        string[] groups=["短词","英文题名","混合词","作者","笔记","组合筛选"];
        string[][] terms=[
            ["扩","标注","矩阵","回归","幽灵"],
            ["Data mining","Vision method","Linear probe","Model design","Inference time"],
            ["模型A","训练B","版本C","噪声D","条件E"],
            ["何一","黄林","方洋","Lee Min","Allen"],
            ["随手记录一","示例记录二","示例记录三","示例记录四","示例记录五"],
            ["组合01","组合02","组合03","组合04","组合05"]];
        async Task<double> Query(string text)
        {
            var watch=Stopwatch.StartNew();
            LibraryQuery=text;
            while(queryCancel!=null && watch.ElapsedMilliseconds<5000)await Task.Delay(5);
            await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ApplicationIdle);
            return watch.Elapsed.TotalMilliseconds;
        }
        await Query("文献");await Query("热身");
        var output=Evidence+"timing.csv";
        await File.WriteAllTextAsync(output,"group,query,ms,correct\n");
        int correct=0,fast=0;
        for(int group=0;group<6;group++)
        for(int index=0;index<5;index++)
        {
            if(group==5){stateFilter="Read";yearFilter=2024;fullFilter=false;extraTag="实验";}
            string term=terms[group][index];
            double ms=await Query(term);
            bool correctRows=term switch
            {
                "幽灵"=>Local.Items.Count==0,
                "扩"=>Local.Items.Count==50 && CountLabel.Text=="101 篇" &&
                    Local.Items.Cast<PaperLine>().All(line=>line.Paper.Id=="perf-1" ||
                        int.Parse(line.Paper.Id[5..]) is >=101 and <=200),
                _=>Local.Items.Count==1 && SelectedPaper?.Id=="perf-"+(group*5+index+1)
            };
            bool ok=hitTerm==term && correctRows && (Local.Items.Count==0 ||
                Local.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem {ActualHeight:>0});
            await File.AppendAllTextAsync(output,$"{groups[group]},{term},{ms.ToString("F2",CultureInfo.InvariantCulture)},{ok}\n");
            if(ok)correct++;
            if(ms<=500 && ok)fast++;
        }
        await CaptureAsync("measured");
        Verify(correct==30,"Search correctness for 30 predetermined queries");
        Verify(fast>=29,"At least 29 out of 30 first screens within 500 ms");
    }
}
