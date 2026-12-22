using System.Net.Http;
using System.Text.Json;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;

namespace ResearchWorkbench.Desktop;

// Only instantiated with --sample --smoke. No public request leaves the test process.
internal sealed class OfflineArxiv(byte[] pdf):HttpMessageHandler
{
    internal const string Address="https://arxiv.org/pdf/2401.00000v1";
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        if(request.RequestUri?.AbsoluteUri!=Address)return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden));
        var response=new HttpResponseMessage(System.Net.HttpStatusCode.OK) {Content=new ByteArrayContent(pdf)};
        response.Content.Headers.ContentType=new("application/pdf");
        return Task.FromResult(response);
    }
}

public partial class MainWindow
{
    private const string JournalSample="Journal of Sample Papers";

    private async Task CheckWebCollectionAsync(CoreWebView2 web)
    {
        if(web.Source!="https://journal.invalid/")throw new InvalidOperationException("Expected offline fixture");
        var project=vm.ProjectId;
        var origin=vm.Origin;
        CollectTitleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Verify(pane==3 && vm.EditSource==Site.Local && TitleEdit.Text=="" && vm.Query==B,
            "Manual entry from the web never borrows a previous local search");
        BackClick(this,new());
        await Task.Delay(300);
        // Trigger the native selection event only on the locally intercepted test page.
        var position=await web.ExecuteScriptAsync("""
            (()=>{
                const range=document.createRange();
                range.selectNodeContents(document.querySelector('h2'));
                getSelection().removeAllRanges();
                getSelection().addRange(range);
                const r=range.getClientRects()[0];
                return [Math.floor(r.left+8),Math.floor(r.top+r.height/2)];
            })()
            """);
        var point=JsonSerializer.Deserialize<int[]>(position)!;
        foreach(string type in new[]{"mousePressed","mouseReleased"})
            await web.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",JsonSerializer.Serialize(
                new{type,x=point[0],y=point[1],button="right",clickCount=1}));
        await UntilAsync(()=>pane==3);
        Verify(vm.Title==JournalSample && vm.EditSource==Site.Web && vm.Origin==origin,
            "Right-click selection creates a reviewable web citation with original lookup context");
        await CaptureAsync("web-citation");
        await SaveAsync();
        var item=(await library.SearchAsync(JournalSample)).Single();
        Verify(item.Fields.Source==Site.Web && item.Projects.Contains(project!) && item.AttachmentId==null &&
            vm.Query==B && vm.ResultLabel.StartsWith("当前条目") && vm.Origin==origin,
            "Web source preserved independently of shortcut and PDF availability");
    }

    private async Task CheckArxivAsync(SiteBrowser page)
    {
        var before=(await library.JobsAsync()).Length;
        Verify(!SaveArxiv.IsVisible && page.Host=="journal.invalid","Ordinary websites have no public PDF command");
        AddressBox.Text=OfflineArxiv.Address;
        AddressClick(this,new());
        await UntilAsync(()=>SaveArxiv.IsVisible && page.Address==OfflineArxiv.Address);
        await Task.Delay(850);
        await CaptureAsync("public-address");
        var dismiss=Dispatcher.InvokeAsync(()=>OwnedWindows.OfType<AttachmentDialog>().Single().Close()).Task;
        await ReceiveArxivAsync();
        await dismiss;
        Verify((await library.JobsAsync()).Length==before,"Preview and cancel create no file task");
        var changed=Dispatcher.InvokeAsync(async ()=>
        {
            var review=OwnedWindows.OfType<AttachmentDialog>().Single();
            try
            {
                review.Query.Text=JournalSample;
                review.Papers.SelectedIndex=0;
                page.Navigate(new("https://publisher.invalid/changed"));
                await UntilAsync(()=>page.Host=="publisher.invalid" && page.Result=="已打开");
                review.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally {if(review.IsVisible)review.Close();}
        }).Task.Unwrap();
        await ReceiveArxivAsync();
        await changed;
        Verify(vm.Message.Contains("网页已改变") && (await library.JobsAsync()).Length==before,
            "A different page during confirmation cancels the public request");
        page.Back();
        await UntilAsync(()=>SaveArxiv.IsVisible && page.Address==OfflineArxiv.Address);
        var decision=Dispatcher.InvokeAsync(async ()=>
        {
            var review=OwnedWindows.OfType<AttachmentDialog>().Single();
            try
            {
                Verify(!review.Confirm.IsEnabled && review.Hint.Text.Contains(OfflineArxiv.Address),
                    "One visible arXiv URL and no implicit target (intercepted test page)");
                review.Query.Text=JournalSample;
                review.Papers.SelectedIndex=0;
                await CaptureDialogAsync(review,"public-confirm");
                vm.Selected=null;
                review.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally {if(review.IsVisible)review.Close();}
        }).Task.Unwrap();
        await ReceiveArxivAsync();
        await decision;
        var wrong=(await library.SearchAsync(JournalSample)).Single();
        Verify(ChosenJob is {State:Stage.Pending,Source:Site.OpenPdf} job && job.PaperId==wrong.Id &&
            (await library.JobsAsync()).Length==before+1,"One confirmed synthetic public PDF goes to review despite changed selection");
        BackClick(this,new());
        page.Back();
        await UntilAsync(()=>page.Host=="journal.invalid" && page.Result=="已打开");
        Verify(pane==2 && !SaveArxiv.IsVisible,"Back hides the public PDF command");
    }

    private async Task CheckPendingReviewAsync()
    {
        var original=vm.Current;
        var wrong=(await library.SearchAsync(JournalSample)).Single();
        var expected=(await library.SearchAsync(B)).Single();
        var job=(await library.JobsAsync()).Single(j=>j.Source==Site.OpenPdf && j.State==Stage.Pending);
        vm.Selected=expected;
        ShowPending(job.Id);
        Verify(job.PaperId==wrong.Id && ChosenJob?.Id==job.Id && ReviewPending.IsEnabled,
            "Title mismatch holds the original target despite a selection change");
        var (first,_)=await PendingDialogAsync(job!,null);
        first.Show();
        await CaptureDialogAsync(first,"pending");
        Verify(first.Thumbnail.Source!=null && !first.Confirm.IsEnabled && first.Papers.SelectedIndex<0,
            "First page shown without inheriting an unrelated paper selection");
        first.Close();
        Verify((await library.JobsAsync()).Single(t=>t.Id==job!.Id).State==Stage.Pending &&
            (await library.GetAsync(wrong.Id))?.AttachmentId==null,"Closing review retains pending bytes and untouched citation");
        var previous=vm.Scope;
        vm.Reset();
        vm.Scope=null;
        Edit(new(B,Source:Site.Local),pending:job);
        Verify(job.ProjectId!=null && vm.CitationProjectId==job.ProjectId &&
            EditScope.Text.Contains(vm.ProjectName(job.ProjectId)),"New citation from pending task keeps the original project");
        BackClick(this,new());
        vm.Reset();
        vm.Scope=previous;
        ShowPending(job.Id);
        var (dialog,_)=await PendingDialogAsync(job!,null);
        var select=Dispatcher.InvokeAsync(async ()=>
        {
            try
            {
                dialog.Query.Text="not present in the sample";
                Verify(dialog.Papers.Items.Count==0 && !dialog.Confirm.IsEnabled,"No candidate cannot confirm");
                dialog.Query.Text=B;
                dialog.Papers.SelectedIndex=0;
                await CaptureDialogAsync(dialog,"attachment");
                dialog.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally {if(dialog.IsVisible)dialog.Close();}
        }).Task.Unwrap();
        bool? confirmed=dialog.ShowDialog();
        await select;
        Verify(confirmed==true && dialog.Choice?.Target.PaperId==expected.Id,"Explicit choice pins the reviewed paper");
        vm.Selected=wrong;
        var completed=await ConfirmFileAsync(job!,dialog.Choice!);
        Verify(completed is { State:Stage.Complete,Reused:true } && completed.Id==job!.Id &&
            completed.AttachmentId==expected.AttachmentId && (await library.GetAsync(wrong.Id))!.AttachmentId==null &&
            vm.Current==original,"Confirmation reuses the file and job and leaves the reader untouched");
    }
}
