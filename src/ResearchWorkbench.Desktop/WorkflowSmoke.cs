using System.Text;
using System.Windows.Controls;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private async Task WaitForReaderAsync(string condition)
    {
        for(int i=0;i<100;i++)
        {
            if(await Reader.CoreWebView2.ExecuteScriptAsync(condition)=="true")return;
            await Task.Delay(90);
        }
        throw new TimeoutException(condition);
    }

    private async Task CheckNewWorkflowAsync()
    {
        var original=vm.Current!;
        var pos=reader.Position;
        var scope=vm.Scope;
        Navigate(0);
        ClearBatch(this,new());
        var first=vm.Projects.Single(p=>p.Name=="扩散模型");
        var second=vm.Projects.Single(p=>p.Name=="模型安全");
        string file=Path.GetFullPath(Evidence+"拖入 论文.pdf");
        var text=Encoding.Latin1.GetString(await File.ReadAllBytesAsync(Sample("B/paper.pdf")));
        var raw=Encoding.Latin1.GetBytes(text.Replace("/Title ("+B+")","/Title ("+"Drop Test Paper".PadRight(B.Length)+")"));
        await File.WriteAllBytesAsync(file,raw);
        var drop=new DataObject(DataFormats.FileDrop,new[]{file});
        await ImportDroppedAsync((string[])drop.GetData(DataFormats.FileDrop,false)!,first);
        Verify(pane==6 && (await library.SearchAsync("Drop Test Paper")).Length==0,"PDF drop previews without committing before confirmation");
        await BatchWorkAsync(CommitFilesAsync);
        Navigate(0);
        var paper=(await library.SearchAsync("Drop Test Paper")).Single();
        Verify(pane==0 && paper.AttachmentId!=null && paper.Projects.Contains(first.Id) &&
            (await File.ReadAllBytesAsync(file)).SequenceEqual(raw),"PDF file drop handler archives and keeps the source");
        await CheckDragRouteAsync(paper,first,second);
        paper=(await library.GetAsync(paper.Id))!;
        Verify(paper.Projects.SequenceEqual([second.Id]) && Projects.SelectedItem is ProjectLine line && line.Project.Id==second.Id &&
            Directory.GetFiles(Path.Combine(library.Paths.Library,second.Name),"Drop Test Paper*.pdf").Length==1 &&
            Directory.GetFiles(Path.Combine(library.Paths.Library,first.Name),"Drop Test Paper*.pdf").Length==0,
            "Project move updates sidebar and the matching disk folder");
        await CaptureAsync("project-move");
        await DragToProjectAsync(paper,first,true);
        paper=(await library.GetAsync(paper.Id))!;
        Verify(paper.Projects.Length==2,"Copy gesture keeps both projects");
        await ImportDroppedAsync([file],first);
        Verify(batch.Single().Status=="疑似重复" && (await library.SearchAsync("Drop Test Paper")).Length==1,
            "Repeated PDF drop stays in review");
        ClearBatch(this,new());
        Navigate(0);
        await OpenAsync(paper,new(2,1));
        if(!reader.Continuous)await ToggleContinuousAsync();
        var web=Reader.CoreWebView2;
        await WaitForReaderAsync("document.querySelector('main[data-page=\"3\"]')?.ready===true");
        await web.ExecuteScriptAsync("scrollTo(0,document.querySelector('main[data-page=\"3\"]').offsetTop-265)");
        await Task.Delay(250);
        await CaptureAsync("continuous");
        await web.ExecuteScriptAsync("scrollTo(0,document.querySelector('main[data-page=\"3\"]').offsetTop+50)");
        await UntilAsync(()=>reader.Position.Page==3 && PageBox.Text=="3");
        Verify(reader.Position.Y>0 && await web.ExecuteScriptAsync("document.querySelectorAll('main').length < 9")=="true",
            "Continuous scroll tracks page number, offset and bounded canvas count");
        await OpenAsync(paper,new(5,1));
        Verify(PageBox.Text=="5" && reader.Position.Page==5,"Direct page jump in continuous mode");
        PenTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForReaderAsync("document.querySelector('main[data-page=\"5\"] .area')?.hidden===false");
        await web.ExecuteScriptAsync("""
            (()=>{
              const el=document.querySelector('main[data-page="5"] .area'),r=el.getBoundingClientRect();
              for(let i=0;i<=60;i++)
                el.dispatchEvent(new PointerEvent(i===0?'pointerdown':i===60?'pointerup':'pointermove',
                  {clientX:r.left+r.width*(.13+i/140),clientY:r.top+r.height*(.225+Math.sin(i/5)*.008),button:0}));
            })()
            """);
        await WaitForReaderAsync("!!document.querySelector('.marks polyline[data-mark]')");
        var ink=(await library.AnnotationsAsync(paper.Id)).Single();
        Verify(ink.IsInk && ink.PageNo==5 && ink.AttachmentId==paper.AttachmentId,"Freehand stroke saved on exact page and attachment");
        await CaptureAsync("ink");
        await CheckInlineToolsAsync(paper);
        await OpenAsync(paper,new(5,1.25,Rotation:90));
        await WaitForReaderAsync("document.querySelector('.marks polyline')?.points.length>20");
        Verify(await web.ExecuteScriptAsync("""
            (()=>{const h=document.querySelector('main[data-page="5"]');
              const p=h.querySelector('polyline').points[0],v=h.viewport;
              const [x,y]=v.convertToPdfPoint(p.x,p.y);
              return Math.abs(x/h.bounds.Right-.13)<.002 && Math.abs(y/h.bounds.Top-.775)<.002;})()
            """)=="true","Ink remains at the original PDF coordinates after rotation and zoom");
        await ToggleContinuousAsync();
        await WaitForReaderAsync("document.querySelectorAll('main').length===1 && !!document.querySelector('#marks polyline')");
        Verify(reader.Position.Page==5,"Returning to single page keeps page and ink");
        await WaitForReaderAsync("document.querySelectorAll('#marks .pin').length===2");
        Verify(true,"Both bookmarks remain visible at rotated zoom and in single page mode");
        File.WriteAllText(Evidence+"ink-id.txt",paper.Id);
        await CloseReadingTabAsync(readingTabs.Single(t=>t.Paper.Id==paper.Id));
        vm.Reset();
        vm.Scope=scope;
        await OpenAsync(original,pos);
    }

    private async Task CheckSavedStrokeAsync()
    {
        var paper=(await library.GetAsync(File.ReadAllText(Evidence+"ink-id.txt")))!;
        var marks=await library.AnnotationsAsync(paper.Id);
        var ink=marks.Single(x=>x.IsInk);
        var bookmark=marks.Single(x=>x.IsBookmark && x.Quote=="");
        await JumpMarkAsync(bookmark);
        await WaitForReaderAsync("document.querySelectorAll('.marks .pin').length===2");
        Verify(bookmark.Comment=="核对这一处实验设置" && reader.Position.Page==5 && reader.Active==bookmark.AttachmentId,
            "Restored bookmark jumps to the exact attachment and retains edited text");
        await JumpMarkAsync(ink);
        await WaitForReaderAsync("!!document.querySelector('.marks polyline[data-mark]')");
        Verify(reader.Position.Page==5 && ink.IsInk && Directory.GetFiles(Path.Combine(library.Paths.Library,"模型安全"),"Drop Test Paper*.pdf").Length==1,
            "Offline restore rebuilds project folders and reopens stored ink");
    }
}
