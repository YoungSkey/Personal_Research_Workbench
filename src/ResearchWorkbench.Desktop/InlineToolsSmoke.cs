using System.Windows.Controls;
using System.Windows.Input;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private async Task CheckInlineToolsAsync(PaperView paper)
    {
        var web=Reader.CoreWebView2;
        Width=1440;
        await UntilAsync(()=>RightSplit.IsVisible && Inspector.ActualWidth>=292);
        double width=Inspector.ActualWidth,original=Reading.ActualWidth;
        var source=PresentationSource.FromVisual(RightSplit)!;
        var key=new KeyEventArgs(Keyboard.PrimaryDevice,source,0,Key.Left){RoutedEvent=Keyboard.KeyDownEvent};
        RightSplit.RaiseEvent(key);
        UpdateLayout();
        SplitterKeyUp(RightSplit,key);
        Verify(Inspector.ActualWidth>width && Reading.ActualWidth<original,"Right splitter increases notes width and keeps PDF visible");
        double changed=Inspector.ActualWidth;
        RightToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(()=>!Inspector.IsVisible && Reading.ActualWidth>original);
        Verify(!RightSplit.IsVisible && reader.Active==paper.AttachmentId && reader.Position.Page==5,
            "Hiding right pane reclaims its width without changing PDF");

        Task Gesture(params double[][] points)=>web.ExecuteScriptAsync("""
            (points=>{
                const area=document.querySelector('main[data-page="5"] .area'),b=area.getBoundingClientRect();
                points.forEach(([x,y],i)=>area.dispatchEvent(new PointerEvent(
                    i===0?'pointerdown':i===points.length-1?'pointerup':'pointermove',
                    {clientX:b.left+x*b.width,clientY:b.top+y*b.height,button:0})));
            })(
            """+System.Text.Json.JsonSerializer.Serialize(points)+")");
        async Task TypeBookmark(string comment)
        {
            await WaitForReaderAsync("document.querySelector('#bookmark-editor').open");
            await web.ExecuteScriptAsync("(()=>{const el=document.querySelector('#bookmark-editor textarea');el.value="+
                System.Text.Json.JsonSerializer.Serialize(comment)+";el.dispatchEvent(new Event('input'));})()");
        }
        async Task CommitBookmark()
        {
            await WaitForReaderAsync("!document.querySelector('#bookmark-editor .save').disabled");
            await web.ExecuteScriptAsync("document.querySelector('#bookmark-editor .save').click()");
            await WaitForReaderAsync("!document.querySelector('#bookmark-editor').open");
        }
        BookmarkTool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(()=>activeTool=="bookmark");
        await Gesture([.13,.35],[.13,.35]);
        await TypeBookmark("回看实验设置与对照组");
        await CaptureAsync("bookmark-editor");
        await CommitBookmark();
        await WaitForReaderAsync("!!document.querySelector('.marks .pin')");
        await web.ExecuteScriptAsync("document.querySelector('.marks .pin').click()");
        await TypeBookmark("核对这一处实验设置");
        await CommitBookmark();
        await WaitForReaderAsync("document.querySelector('.marks .pin')?.title==='核对这一处实验设置'");
        Verify(!Inspector.IsVisible && pane==1,"Create and edit a page bookmark without opening notes");

        await web.ExecuteScriptAsync("""
            (()=>{
                const node=[...document.querySelectorAll('main[data-page="5"] .textLayer span')].find(s=>s.textContent.trim().length>6);
                const range=new Range();range.selectNodeContents(node);
                getSelection().removeAllRanges();getSelection().addRange(range);
                dispatchEvent(new MouseEvent('mouseup'));
                document.querySelector('[data-action=bookmark]').click();
            })()
            """);
        await TypeBookmark("复习原文");
        await CommitBookmark();
        await WaitForReaderAsync("document.querySelectorAll('.marks .pin').length===2");
        Verify((await library.AnnotationsAsync(paper.Id)).Any(m=>m.IsBookmark && m.Quote!="" && m.PageNo==5),
            "Selection bookmark retains the excerpt and page");
        BookmarkClick(this,new());
        await UntilAsync(()=>activeTool=="bookmark");
        await Gesture([.4,.2],[.4,.2]);
        await WaitForReaderAsync("document.querySelector('#bookmark-editor').open");
        Verify(await web.ExecuteScriptAsync("document.querySelector('#bookmark-editor .save').disabled")=="true",
            "Blank bookmark cannot be submitted");
        await web.ExecuteScriptAsync("document.querySelector('#bookmark-editor .cancel').click()");
        AreaClick(this,new());
        await UntilAsync(()=>activeTool=="area");
        var confirm=ConfirmAreaAsync();
        await Gesture([.13,.415],[.4,.47],[.52,.48]);
        await confirm;
        await WaitForReaderAsync("!!document.querySelector('.marks div[data-mark]')");
        Verify(!Inspector.IsVisible && pane==1 && !Side.IsVisible,"Area save preserves hidden right pane");

        PenClick(this,new());
        await UntilAsync(()=>activeTool=="pen");
        await Gesture([.2,.34],[.35,.41],[.5,.48]);
        await WaitForReaderAsync("document.querySelectorAll('.marks polyline').length===2");
        EraserClick(this,new());
        await UntilAsync(()=>activeTool=="eraser");
        await Gesture([.22,.46],[.22,.46]);
        Verify((await library.AnnotationsAsync(paper.Id)).Count(m=>m.IsInk)==2,"Blank part of stroke bounds is not an eraser hit");
        await UntilAsync(()=>activeTool=="");
        EraserClick(this,new());
        await UntilAsync(()=>activeTool=="eraser");
        await Gesture([.32,.3],[.32,.54]);
        await WaitForReaderAsync("document.querySelectorAll('.marks polyline').length===1");
        var marks=await library.AnnotationsAsync(paper.Id);
        Verify(marks.Length==4 && marks.Count(m=>m.IsBookmark)==2 && marks.Count(m=>m.IsInk)==1 &&
            marks.Any(m=>!m.IsInk && !m.IsBookmark),"Eraser crosses one stroke and leaves bookmarks, area and other ink");
        await CaptureAsync("erased");
        await web.ExecuteScriptAsync("dispatchEvent(new KeyboardEvent('keydown',{key:'Escape'}))");
        await UntilAsync(()=>activeTool=="");
        RightToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(()=>Inspector.IsVisible && Math.Abs(Inspector.ActualWidth-changed)<2);
        Verify(reader.Position.Page==5,"Restoring right pane preserves adjusted width and reading position");
        RightSplit.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left)
            {RoutedEvent=Control.MouseDoubleClickEvent});
        await UntilAsync(()=>Math.Abs(Inspector.ActualWidth-320)<2);
        Verify(true,"Double click on divider restores the 320 DIP details pane");
        ShowNotes(this,new());
        await CaptureAsync("reading-tools");
        Width=980;
        await UntilAsync(()=>Grid.GetRow(ReaderTools)==1);
        await CaptureAsync("tools-compact");
        Verify(ReaderTools.ActualWidth<=Reading.ActualWidth && PenTool.IsVisible && BookmarkTool.IsVisible && PdfFind.IsVisible,
            "Compact toolbar includes page and markup tools");
        Width=1440;
        await UntilAsync(()=>Grid.GetRow(ReaderTools)==0);
    }
}
