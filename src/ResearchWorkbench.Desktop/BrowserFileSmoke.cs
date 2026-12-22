using Microsoft.Web.WebView2.Core;
using System.Text;
using System.Windows.Controls;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private async Task CheckBrowserFilesAsync()
    {
        const string title="Manual browser PDF";
        var original=vm.Current;
        var position=reader.Position;
        Width=1440;Height=810;
        var paper=await library.SaveAsync(new(Keys.New(),new(title,Source:Site.Web),vm.ProjectId,KeepSeparate:true));
        await ReloadCatalogAsync();
        SidePane();
        Providers.SelectedValue=Site.Cnki;
        var browser=await GetBrowserAsync(Site.Cnki);
        var web=browser.View.CoreWebView2;
        var pdf=Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(demo!).Replace(
            "/Title ("+B+")","/Title ("+title.PadRight(B.Length)+")"));
        const string home="https://review.invalid/",direct=home+"article",preview=home+"article.pdf";
        web.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
        web.WebResourceRequested+=(_,e)=>
        {
            string url=e.Request.Uri;
            if(url==direct || url==preview)
            {
                string kind=url==direct?"attachment":"inline";
                e.Response=web.Environment.CreateWebResourceResponse(new MemoryStream(pdf,false),200,"OK",
                    $"Content-Type: application/pdf\r\nContent-Disposition: {kind}; filename=paper.pdf\r\nContent-Length: {pdf.Length}\r\nCache-Control: no-store");
            }
            else
                e.Response=web.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(
                    "<meta charset=utf-8><h2>本地期刊样例</h2><a href='/article'>下载论文 PDF</a>")),200,"OK","Content-Type: text/html; charset=utf-8");
        };
        async Task OpenPage(string address)
        {
            await OpenHomeAsync(new(address));
            await UntilAsync(()=>browser.Result=="已打开" && browser.Address==address);
        }
        async Task Respond(bool allow)
        {
            await UntilAsync(()=>OwnedWindows.OfType<LibraryDialog>().Any(w=>w.Title=="下载论文 PDF"));
            var prompt=OwnedWindows.OfType<LibraryDialog>().Single(w=>w.Title=="下载论文 PDF");
            if(!allow){prompt.Close();return;}
            Verify(prompt.Hint.Text.Contains("review.invalid"),"Download prompt shows the browser source");
            await CaptureDialogAsync(prompt,"download-confirm");
            prompt.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        async Task Review()
        {
            await UntilAsync(()=>OwnedWindows.OfType<AttachmentDialog>().Any() || !browser.IsDownloading,25);
            var dialog=OwnedWindows.OfType<AttachmentDialog>().FirstOrDefault();
            if(dialog==null)
            {
                var last=(await library.JobsAsync()).FirstOrDefault();
                throw new InvalidOperationException($"No download review: {last?.State} {last?.Error} events={browser.DownloadEvents}");
            }
            Verify(dialog.Thumbnail.Source!=null && dialog.Choice==null && dialog.Papers.SelectedIndex<0,
                "Downloaded PDF reaches first-page review with no inferred paper");
            dialog.Query.Text=title;
            dialog.Papers.SelectedIndex=0;
            await CaptureDialogAsync(dialog,"download-review");
            dialog.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(()=>!browser.IsDownloading && !loadingPreview);
            Verify(ChosenJob?.State==Stage.Complete && ChosenJob.PaperId==paper.PaperId,"PDF confirmed into the chosen library paper");
        }

        await OpenPage(home);
        int count=(await library.JobsAsync()).Length;
        await web.ExecuteScriptAsync("document.querySelector('a').click()");
        await Respond(false);
        await UntilAsync(()=>!browser.IsDownloading);
        Verify((await library.JobsAsync()).Length==count,"Cancelled download creates no task");
        browser.Navigate(new(direct));
        await Respond(true);
        await Review();
        var target=(await library.GetAsync(paper.PaperId!))!;
        string copy=Path.GetFullPath(Evidence+"另存 论文.pdf");
        await library.SavePdfCopyAsync(ChosenJob!.Id,copy);
        Verify((await File.ReadAllBytesAsync(copy)).SequenceEqual(pdf) &&
            (await library.ReadAsync(target.AttachmentId!)).Bytes.SequenceEqual(pdf),"Custom output matches verified library attachment");
        File.WriteAllText(Evidence+"web-pdf-id.txt",target.AttachmentId);
        BackClick(this,new());
        await OpenPage(preview);
        await Task.Delay(850);
        Verify(DownloadPdf.IsVisible,"Browser PDF preview download button visible");
        var action=Dispatcher.InvokeAsync(()=>DownloadPdf.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        await Respond(true);
        await action;
        await Review();
        Verify((await library.VersionsAsync(target.Id)).Length==1,"Browser preview reuses the same PDF after confirmation");
        await browser.StopAsync(false);
        WebPanel.Children.Remove(browser.View);
        browsers.Remove(Site.Cnki);
        Providers.SelectedValue=Site.Fixture;
        TaskFilter.SelectedIndex=0;
        vm.Reset();
        if(original!=null)await OpenAsync(original,position);
    }
}
