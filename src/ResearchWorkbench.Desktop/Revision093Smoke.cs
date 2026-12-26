using System.Windows.Controls;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private async Task Check093Async()
    {
        var paper=vm.Current??(await library.SearchAsync(A)).Single();
        Width=1440;Height=810;
        await OpenAsync(paper,new(7,1));
        ShowDetails(this,new());
        UpdateLayout();
        Verify(Details.IsVisible && ManageVersions.IsVisible && !EditMetadata.IsVisible &&
            !MergeMetadata.IsVisible && !ExtraFile.IsVisible && !MainAction.IsVisible,
            "Reading details retain versions and omit document management actions");
        await CaptureAsync("093-reading-sidebar");

        var web=Reader.CoreWebView2;
        Task Gesture(string page)=>web.ExecuteScriptAsync("""
            (()=>{const el=document.querySelector('main[data-page="PAGE"] .area'),b=el.getBoundingClientRect();
                for(const [type,x,y] of [["pointerdown",.2,.25],["pointermove",.4,.32],["pointerup",.4,.32]])
                    el.dispatchEvent(new PointerEvent(type,{clientX:b.left+x*b.width,clientY:b.top+y*b.height,button:0}));
            })()
            """.Replace("PAGE",page));
        async Task Fill(string value)
        {
            await WaitForReaderAsync("document.querySelector('#bookmark-editor').open");
            await web.ExecuteScriptAsync("(()=>{const e=document.querySelector('#bookmark-editor textarea');e.value="+
                System.Text.Json.JsonSerializer.Serialize(value)+";e.dispatchEvent(new Event('input'));})()");
            await WaitForReaderAsync("!document.querySelector('#bookmark-editor .save').disabled");
            await UntilAsync(()=>reader.HasEditor && activeTool=="");
        }
        async Task Save()
        {
            await web.ExecuteScriptAsync("document.querySelector('#bookmark-editor .save').click()");
            await WaitForReaderAsync("!document.querySelector('#bookmark-editor').open");
            await UntilAsync(()=>!reader.HasEditor);
        }

        BookmarkClick(this,new());
        await WaitForReaderAsync("document.querySelector('main[data-page=\"7\"] .area')?.hidden===false");
        await Gesture("7");
        await Fill("跨页书签");
        Verify(await web.ExecuteScriptAsync("!document.querySelector('#bookmark-editor').matches(':modal') && getComputedStyle(document.documentElement).overflowY!=='hidden'")=="true",
            "Bookmark editor is nonmodal and returns to ordinary reading immediately");
        await CaptureAsync("093-modeless-bookmark");
        await OpenAsync(paper,new(8,1.25));
        await WaitForReaderAsync("document.querySelector('#bookmark-editor').open && document.querySelector('#bookmark-editor strong').textContent.includes('第 7 页') && document.querySelector('#bookmark-editor textarea').value==='跨页书签'");
        Verify(reader.Position.Page==8,"Page jump and zoom work while retaining original draft and page");
        await Save();
        var bookmark=(await library.AnnotationsAsync(paper.Id)).Single(m=>m.Comment=="跨页书签");
        Verify(bookmark.PageNo==7 && bookmark.AttachmentId==paper.AttachmentId,"Bookmark saved to captured page and original PDF");

        AreaClick(this,new());
        await WaitForReaderAsync("document.querySelector('main[data-page=\"8\"] .area')?.hidden===false");
        await Gesture("8");
        await Fill("跨页区域");
        await web.ExecuteScriptAsync("document.querySelector('#bookmark-editor select').value='Mint'");
        await CaptureAsync("093-modeless-area");
        await OpenAsync(paper,new(9,1,Rotation:90));
        await WaitForReaderAsync("document.querySelector('#bookmark-editor').open && document.querySelector('#bookmark-editor strong').textContent.includes('第 8 页')");
        await Save();
        var area=(await library.AnnotationsAsync(paper.Id)).Single(m=>m.Comment=="跨页区域");
        Verify(area.Kind=="Area" && area.PageNo==8 && area.Color=="Mint" && area.AttachmentId==paper.AttachmentId,
            "Area keeps captured page geometry and chosen color across rotation");

        await EditMarkAsync(bookmark);
        await Fill("未保存书签");
        await web.ExecuteScriptAsync("document.querySelector('#bookmark-editor .cancel').click()");
        await UntilAsync(()=>!reader.HasEditor);
        Verify((await library.AnnotationsAsync(paper.Id)).Single(m=>m.Id==bookmark.Id).Comment=="跨页书签",
            "Cancel existing mark editor leaves stored content unchanged");

        await OpenAsync(paper,new(9,1));
        await web.ExecuteScriptAsync("""
            (()=>{const node=[...document.querySelectorAll('main[data-page="9"] .textLayer span')].find(s=>s.textContent.trim().length>6);
                const range=new Range();range.selectNodeContents(node);
                getSelection().removeAllRanges();getSelection().addRange(range);
                dispatchEvent(new MouseEvent('mouseup'));
                document.querySelector('[data-action=comment]').click();})()
            """);
        await Fill("文字评论");
        Verify(await web.ExecuteScriptAsync("!document.querySelector('#bookmark-editor').matches(':modal')")=="true","Selected text comment also uses a nonmodal panel");
        await Save();
        Verify((await library.AnnotationsAsync(paper.Id)).Any(m=>m.PageNo==9 && m.Kind=="Text" && m.Comment=="文字评论" && m.Quote!=""),
            "Selected text comment preserves its quote and exact page");

        PenClick(this,new());
        await WaitForReaderAsync("document.querySelector('main[data-page=\"9\"] .area')?.hidden===false");
        await Gesture("9");
        await UntilAsync(()=>activeTool=="");
        await WaitForReaderAsync("!!document.querySelector('.marks polyline')");
        Verify(true,"One pen gesture returns to ordinary reading");

        Navigate(0);
        SelectFilter("inbox");
        await ReloadCatalogAsync();
        Verify(Visuals<TextBlock>(InboxNav).Any(x=>x.Text=="未分类文献") &&
            Local.Items.Cast<PaperLine>().All(x=>x.Paper.Projects.Length==0),"Unclassified label preserves no-project semantics");
        await CaptureAsync("093-unclassified");

        var failed=await library.AcceptAsync(new(Keys.New(),null,Site.Local),(_,_)=>throw new IOException("sample failure"),validator.InspectAsync,default);
        var pending=await library.AcceptAsync(new(Keys.New(),null,Site.Local),library.Import(Sample("B/paper.pdf")),validator.InspectAsync,default);
        Verify(failed.State==Stage.Failed && pending.State==Stage.Pending,"Sample terminal and pending jobs prepared");
        JobsClick(this,new());
        await vm.RefreshJobsAsync();
        await UntilAsync(()=>TaskPane.IsVisible);
        TaskList.SelectedItem=TaskList.Items.Cast<JobLine>().Single(x=>x.Job.Id==failed.Id);
        Verify(ClearTask.IsEnabled && ClearTasks.IsEnabled,"Selected terminal job and clear-all controls enabled");
        await CaptureAsync("093-task-before");
        await ClearTaskRecordsAsync(false);
        Verify(vm.Transfers.All(j=>j.Id!=failed.Id) && (await library.JobsAsync()).Any(j=>j.Id==failed.Id),"Single clear hides only task record");
        TaskFilter.SelectedIndex=2;
        TaskList.SelectedItem=TaskList.Items.Cast<JobLine>().Single(x=>x.Job.Id==pending.Id);
        Verify(!ClearTask.IsEnabled && ClearTasks.IsEnabled,"Pending cannot be cleared; clear all covers terminal records across filters");
        await ClearTaskRecordsAsync(true);
        Verify(vm.Transfers.Any(j=>j.Id==pending.Id) && vm.Transfers.All(j=>!CanClearTask(j)) &&
            (await library.JobsAsync()).Any(j=>j.State==Stage.Complete) && (await library.GetAsync(paper.Id))?.AttachmentId==paper.AttachmentId,
            "Clear all preserves pending, original transfer history and PDF association");
        TaskFilter.SelectedIndex=0;
        await CaptureAsync("093-task");
    }
}
