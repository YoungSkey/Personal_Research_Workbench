using System.Windows.Controls;
using System.Windows.Media;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private async Task CheckReleaseLayoutAsync()
    {
        // Exercise the logical work areas of a 1920x1080 display. No system DPI changes.
        foreach(var (width,height) in new[] { (1440,810),(1280,688),(960,516),(800,490) })
        {
            Width=width;
            Height=height;
            await CaptureAsync("web-"+width);
            bool Fits(FrameworkElement control)
            {
                var point=control.TranslatePoint(new Point(),Root);
                return control.IsVisible && control.ActualWidth>12 && control.ActualHeight>10 &&
                    point.X>=-1 && point.Y>=-1 && point.X+control.ActualWidth<=Root.ActualWidth+1 &&
                    point.Y+control.ActualHeight<=Root.ActualHeight+1;
            }
            var dpi=VisualTreeHelper.GetDpi(Root);
            File.AppendAllText(Evidence+"layout.txt",
                $"{ActualWidth}x{ActualHeight} DIP, actual scale {dpi.DpiScaleX:P0}, browser {WebPanel.ActualWidth}x{WebPanel.ActualHeight}, address {AddressBox.ActualWidth}, host {ActiveHost.ActualWidth}\n");
            Verify(Fits(ReturnButton) && Fits(ActiveHost) && ActiveHost.Text=="journal.invalid" &&
                Fits(AddressBox) && Fits(GoButton) && Fits(CollectTitleButton) && Fits(AddPdfButton) && Fits(Expand) && Fits(WebPanel)
                && WebPanel.ActualHeight>=100,$"Address, host, page, collection and return controls at {width}x{height} DIP");
            Verify(Fits(LocalSearchButton),$"Global local search reachable at {width} DIP");
            var search=Dispatcher.InvokeAsync(async ()=>{
                await UntilAsync(()=>localSearch!=null);
                var dialog=localSearch!;
                await UntilAsync(()=>dialog.SearchStatus.Text!="正在查找本地文献…");
                Verify(dialog.IsVisible && dialog.SearchInput.ActualWidth>50,$"Independent search fits at {width} DIP");
                dialog.Close();
            }).Task.Unwrap();
            await ShowLocalSearchAsync();
            await search;
            Verify(Fits(WebPanel) && pane==2,$"Closing search preserves browser at {width} DIP");
        }
        Width=1440;Height=810;
        UpdateLayout();
    }

    private async Task CheckImportInputAsync()
    {
        var source=Sample("sample.ris");
        var before=await File.ReadAllBytesAsync(source);
        var files=new DataObject(DataFormats.FileDrop,new[]{source,Sample("citation.bib")});
        await PreviewDropAsync(files);
        var after=await File.ReadAllBytesAsync(source);
        Verify(batch.Count==2 && batch.All(row=>row.Available) && before.SequenceEqual(after),
            "FileDrop preview processes RIS and BibTeX and retains sources");
        const string text="TY  - JOUR\nTI  - 中文粘贴检查\nAU  - 林, 青\nER  -\n\nTY  - JOUR\nTI  - A Pasted Record\nER  -";
        var paste=new DataObject(DataFormats.UnicodeText,text);
        await PreviewPasteAsync(paste);
        Verify(batch.Count==4 && batch[2].Title=="中文粘贴检查" && batch[3].Title=="A Pasted Record" &&
            (await library.SearchAsync("中文粘贴检查")).Length==0,"Unicode paste data previews two entries without committing");
        await PreviewPasteAsync(new DataObject());
        Verify(batch.Count==4 && vm.Message.Contains("剪贴板"),"Empty clipboard data retains preview");
        batch.Clear();
        BatchHint();
    }

    private async Task CheckPdfKeysAsync()
    {
        string result=await Reader.CoreWebView2.ExecuteScriptAsync("""
            (()=>{
                const key=(target,k,extra={})=>target.dispatchEvent(new KeyboardEvent('keydown',
                    {key:k,bubbles:true,cancelable:true,...extra}));
                key(window,'f',{ctrlKey:true});
                const field=document.querySelector('#find input');
                const opened=!document.getElementById('find').hidden && document.activeElement===field;
                key(field,'Enter',{isComposing:true});
                key(field,'Escape',{isComposing:true});
                key(field,'w',{ctrlKey:true,repeat:true});
                const retained=!document.getElementById('find').hidden;
                key(field,'Escape');
                return opened && retained && document.getElementById('find').hidden;
            })()
            """);
        await Task.Delay(120);
        Verify(result=="true" && readingTabs.Count==1 && !closingTab,"PDF Ctrl+F, IME composition and repeated Ctrl+W");
        await Reader.CoreWebView2.ExecuteScriptAsync("dispatchEvent(new KeyboardEvent('keydown',{key:'w',ctrlKey:true,cancelable:true}))");
        await UntilAsync(()=>!closingTab && readingTabs.Count==0 && pane==0);
        Verify(vm.Current==null && reader.Active=="","Reader Ctrl+W closes the active PDF");
    }
}
