using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    // Opt-in desktop checks. App restricts this route to a disposable sample root.
    private const string Evidence="artifacts/smoke/";
    private static void Verify(bool ok,string step)
    {
        File.AppendAllText(Evidence+"checks.txt",(ok?"OK ":"FAIL ")+step+Environment.NewLine);
        if(!ok)throw new InvalidOperationException(step);
    }
    private static async Task UntilAsync(Func<bool> ready,int seconds=12)
    {
        var elapsed=Stopwatch.StartNew();
        while(!ready() && elapsed.Elapsed.TotalSeconds<seconds)await Task.Delay(80);
        if(!ready())throw new TimeoutException("Desktop condition");
    }
    private async Task CaptureAsync(string name)
    {
        await Task.Delay(450);
        UpdateLayout();
        var root=(FrameworkElement)Content;
        var bitmap=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
        bitmap.Render(root);
        foreach(var web in new WebView2?[]{Reader,Browser?.View})
        {
            if(web==null || !web.IsVisible || web.ActualHeight<1 || web.CoreWebView2==null)continue;
            using var stream=new MemoryStream();
            await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
            stream.Position=0;
            var image=BitmapFrame.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
            var layer=new DrawingVisual();
            using(var dc=layer.RenderOpen())dc.DrawImage(image,new Rect(web.TranslatePoint(new Point(),root),web.RenderSize));
            bitmap.Render(layer);
        }
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file=File.Create(Evidence+name+".png");
        png.Save(file);
    }
    private async Task DesktopTransferChecksAsync()
    {
        var first=(await library.SearchAsync(B)).Single();
        var project=vm.Projects.Single(p=>p.Name=="模型安全");
        const string title="An Audit of Model Updates";
        var second=(await library.SearchAsync(title)).FirstOrDefault();
        if(second==null)
        {
            var created=await library.SaveAsync(new(Keys.New(),new(title),project.Id));
            second=(await library.GetAsync(created.PaperId!))!;
        }
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var b=new Intent(Keys.New(),new(first.Id,first.Revision,first.Projects.Single()),Site.Local);
        var slow=library.AcceptAsync(b,async (path,ct)=>{
            waiting.SetResult();
            await release.Task.WaitAsync(ct);
            await library.Import(Sample("copy.pdf"))(path,ct);
        },validator.InspectAsync,default);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.Scope=project;
        var c=new Intent(Keys.New(),new(second.Id,second.Revision,project.Id),Site.Local);
        var fast=await library.AcceptAsync(c,library.Import(Sample("C/paper.pdf")),validator.InspectAsync,default);
        var repeat=await library.AcceptAsync(b,library.Import(Sample("copy.pdf")),validator.InspectAsync,default);
        release.SetResult();
        var last=await slow;
        Verify(fast.State==Stage.Complete && last.State==Stage.Complete && last.Id==repeat.Id &&
            last.AttachmentId==first.AttachmentId && fast.AttachmentId!=last.AttachmentId,"Reversed B/C jobs and repeated B, actual PDF.js");
        var interrupted=await library.AcceptAsync(b with { OperationId=Keys.New() },library.Import(Sample("copy.pdf")),validator.InspectAsync,new(true));
        Verify(interrupted.State==Stage.Cancelled && (await library.GetAsync(first.Id))?.AttachmentId==first.AttachmentId,"Cancellation preserves previous PDF");
        vm.Scope=vm.Projects.Single(p=>p.Name=="扩散模型");
    }
    private async Task CheckWebPaneAsync()
    {
        // This test owns a disposable profile. Intercept every resource before any navigation.
        var pane=await GetBrowserAsync(Site.Cnki);
        var core=pane.View.CoreWebView2;
        core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
        var routes=new HashSet<string>();
        core.WebResourceRequested+=(_,e)=>
        {
            var url=e.Request.Uri;
            routes.Add(url);
            if(url==OfflineArxiv.Address)
            {
                e.Response=core.Environment.CreateWebResourceResponse(new MemoryStream(demo!,false),200,"OK",
                    $"Content-Type: application/pdf\r\nContent-Disposition: inline\r\nContent-Length: {demo!.Length}\r\nCache-Control: no-store");
                return;
            }
            var page=url switch
            {
                "https://journal.invalid/"=>"""
                  <!doctype html><meta charset="utf-8"><title>Journal</title>
                  <style>body{font:16px 'Microsoft YaHei UI';color:#24394e;padding:24px}iframe{border:0;width:100%}</style>
                  <p>离线浏览器测试 · 跨站资源</p><h2>Journal of Sample Papers</h2>
                  <script src="https://assets.invalid/site.js"></script>
                  <iframe src="https://frame.invalid/"></iframe>
                  """,
                "https://assets.invalid/site.js"=>"document.title='Sample ready'",
                "https://frame.invalid/"=>"<p>Embedded content</p>",
                _=>"<p>Offline test</p>"
            };
            string type=url.EndsWith(".js")?"application/javascript":"text/html";
            e.Response=core.Environment.CreateWebResourceResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(page)),200,"OK","Content-Type: "+type+"; charset=utf-8");
        };
        Providers.SelectedValue=Site.Fixture;
        Verify(AddressBar.IsVisible && policy.CanBrowse(Site.Cnki),"Address entry available directly from sample start");
        AddressBox.Text="journal.invalid";
        GoButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        await UntilAsync(()=>core.DocumentTitle=="Sample ready" && pane.Result=="已打开" && routes.Contains("https://frame.invalid/"));
        Verify(pane.Source==Site.Web && AddressBox.Text=="https://journal.invalid/" && pane.Host=="journal.invalid" &&
               core.Settings.IsScriptEnabled && !core.Settings.AreHostObjectsAllowed && !core.Settings.IsWebMessageEnabled &&
               routes.All(url=>!url.Contains('?')) && vm.Query==B,"Manual address, cross-site script and frame, no query or host bridge");
        await CaptureAsync("browser");
        await CheckReleaseLayoutAsync();
        await CheckWebCollectionAsync(core);
        AddressBox.Text="file:///not-a-page";
        AddressClick(this,new());
        Verify(core.Source=="https://journal.invalid/" && vm.Message.Contains("HTTP"),"Address bar refuses local files");
        AddressBox.Text="https://publisher.invalid/paper";
        AddressClick(this,new());
        await UntilAsync(()=>pane.Host=="publisher.invalid" && pane.Result=="已打开");
        pane.Back();
        await UntilAsync(()=>pane.Host=="journal.invalid" && pane.Result=="已打开");
        Verify(AddressBox.Text=="https://journal.invalid/","Back updates the address bar");
        await CheckArxivAsync(pane);
        var isolated=await GetBrowserAsync(Site.Fixture);
        isolated.View.Visibility=Visibility.Collapsed;
        var other=isolated.View.CoreWebView2.CookieManager;
        const string url="https://sample.invalid/";
        other.AddOrUpdateCookie(other.CreateCookie("fixture","one","sample.invalid","/"));
        var current=core.CookieManager;
        current.AddOrUpdateCookie(current.CreateCookie("web","two","sample.invalid","/"));
        Verify((await current.GetCookiesAsync(url)).Single().Name=="web" &&
            (await other.GetCookiesAsync(url)).Single().Name=="fixture","Same host isolated across two browser profiles");
        await pane.StopAsync(true);
        WebPanel.Children.Remove(pane.View);
        browsers.Remove(Site.Cnki);
        var reopened=await GetBrowserAsync(Site.Cnki);
        Verify((await reopened.View.CoreWebView2.CookieManager.GetCookiesAsync(url)).Count==0 &&
            (await other.GetCookiesAsync(url)).Single().Name=="fixture","Clearing one profile preserves the other after reopen");
        await reopened.StopAsync(false);
        WebPanel.Children.Remove(reopened.View);
        browsers.Remove(Site.Cnki);
    }

    public async Task SmokeAsync(string[] args)
    {
        File.AppendAllText(Evidence+"checks.txt",$"Run {DateTimeOffset.Now:O} WebView2 {runtime}\n");
        if(args.Contains("--check-102")){await Check102Async();Close();return;}
        if(args.Contains("--check-101")){await Check101Async();Close();return;}
        if(args.Contains("--check-097-trash")){await Check097TrashAsync();Close();return;}
        if(args.Contains("--check-095")){await Check095Async();Close();return;}
        if(args.Contains("--check-094")){await Check094Async();Close();return;}
        if(args.Contains("--check-093")){await Check093Async();Close();return;}
        if(args.Contains("--check-092")){await Check092Async();Close();return;}
        if(args.Contains("--check-091")){await Check091Async();Close();return;}
        if(args.Contains("--check-library-ui")){await CheckNewWorkflowAsync();Close();return;}
        if(args.Contains("--check-browser-pdf")){await CheckBrowserFilesAsync();Close();return;}
        if(args.Contains("--measure")){await MeasureSearchAsync();Close();return;}
        if(runtime==null)
        {
            Verify(!ready && Health.Text.Contains("WebView2"),"Runtime unavailable, local library open");
            Verify((await library.SearchAsync("不应命中的降级检索样例")).Length==0,"Local search works without WebView2");
            await CaptureAsync("degraded");
            Verify(ReaderHelp.IsVisible && Health.Text.Contains("修复"),"Persistent repair help when the runtime is unavailable");
            if(Inspected is {AttachmentId:not null,Deleted:null})
            {
                Verify(!Kind.Text.Contains("本地可读") && MainAction.Content.ToString()!.Contains("修复"),
                    "Stored PDF is not advertised as readable without a reader");
                MainAction.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                UpdateLayout();
                Verify(SettingsPane.IsVisible && Health.IsVisible,"Unavailable reader action leads to repair instructions");
                BackClick(this,new());
            }
            if(File.Exists(Evidence+"restored.txt"))
            {
                Verify(library.Paths.Library==Locations.ForUser(Path.GetFullPath(Evidence),true).Library,
                    "Rollback opened the original sample without WebView2");
                Verify(await VerifyBackupAsync(File.ReadAllText(Evidence+"backup.txt")),"Verify backup without WebView2");
            }
            Close();return;
        }
        Verify(reader.Pages==18 && reader.Position.Page==7 && reader.HasText,"A page 7 rendered");
        if(args.Contains("--reopen"))
        {
            var saved=(await library.SearchAsync(B)).Single();
            vm.Capture(reader.Position);
            await OpenAsync(saved);
            Verify(reader.Pages==9 && browsers.Count==0,"B opens after restart with both WebViews offline");
            await CaptureAsync("offline");
            await ReturnAsync();
            Verify(vm.Current?.Title==A && reader.Position.Page==7 && reader.Position.Scale==1.25 && browsers.Count==0,"Offline return to A");
            if(File.Exists(Evidence+"restored.txt"))
            {
                if(File.Exists(Evidence+"web-pdf-id.txt"))
                {
                    var file=await library.ReadAsync(File.ReadAllText(Evidence+"web-pdf-id.txt"));
                    var savedCopy=await File.ReadAllBytesAsync(Evidence+"另存 论文.pdf");
                    Verify(file.Bytes.SequenceEqual(savedCopy),"Restored web PDF opens offline and matches the chosen copy");
                }
                if(File.Exists(Evidence+"ink-id.txt"))await CheckSavedStrokeAsync();
                if(File.Exists(Evidence+"draft-id.txt"))await CheckOfflineMarksAsync();
                Verify(library.Paths.Library==File.ReadAllText(Evidence+"restored.txt") && (await library.JobsAsync()).Length==0,
                    "Offline restart opened the restored library without tasks");
                var previous=await library.PreviousLibraryAsync();
                SettingsClick(this,new());
                await UntilAsync(()=>SettingsPane.IsVisible);
                BackupPanel.BringIntoView();
                await CaptureAsync("rollback");
                Verify(previous!=null,"Previous library passes file and database checks");
                Verify(ReturnLibrary.IsVisible && ReturnLibrary.IsEnabled && ReturnLibrary.ActualWidth>0,
                    "Previous library button is available in settings");
                Verify(PreviousLocation.IsVisible && PreviousLocation.Text.EndsWith(previous!.Directory,StringComparison.OrdinalIgnoreCase),
                    "Previous location matches the rollback target");
                Verify(await QueueLibraryAsync(previous!),"Confirmed return to original sample");
            }
            Close();return;
        }
        Width=1440; Height=810;
        await CaptureAsync("reader");
        var savedPosition=reader.Position;
        await OpenAsync(vm.Current,new(8,1.25));
        Verify(reader.Position.Page==8 && reader.Pages==18,"In-document page turn");
        await OpenAsync(vm.Current,savedPosition);
        Navigate(0);
        notes=false;
        await ReloadCatalogAsync(vm.Current!.Id);
        Verify(SelectedPaper?.Title==A && Local.Items.Count>=1,"Library, actual selection and metadata");
        await CaptureAsync("library");
        ReadState.IsDropDownOpen=true;
        await UntilAsync(()=>ReadState.IsDropDownOpen && ReadState.Items.Count==4);
        ReadState.IsDropDownOpen=false;
        Width=880;
        await Task.Delay(200);
        Verify(LibraryPanel.IsVisible && !Inspector.IsVisible && !Navigation.IsVisible,"Narrow library is single pane");
        ShowDetails(this,new());
        Verify(!LibraryPanel.IsVisible && Inspector.IsVisible,"Narrow detail replaces library");
        BackClick(this,new());
        Width=1440;
        await Task.Delay(200);
        ShowNotes(this,new());
        string originalNote=NoteEditor.Text;
        NoteEditor.AppendText(" #阅读测试");
        await FlushNotesAsync();
        Verify((await library.GetAsync(vm.Current.Id))!.Fields.Note.EndsWith("#阅读测试"),"Note editor writes to selected record");
        NoteEditor.Text=originalNote;
        await FlushNotesAsync();
        BatchClick(this,new());
        await CheckImportInputAsync();
        await BatchWorkAsync(ct=>PreviewFilesAsync([Sample("citation.bib"),Sample("sample.ris"),Sample("A/paper.pdf"),Sample("broken.pdf")],ct));
        Verify(batch.Count==4 && batch.Any(c=>c.Status=="无法导入") && batch.Any(c=>c.Status=="疑似重复"),"Batch preview detects duplicates and invalid PDF");
        int priorCount=(await library.SearchAsync(B)).Length;
        await CaptureAsync("import");
        Verify(ImportPane.ActualWidth>300 && BatchList.IsVisible,"Visible import preview");
        await File.WriteAllTextAsync(Evidence+"unique.ris","TY  - JOUR\nTI  - A Synthetic Reading List\nPY  - 2026\nER  -");
        foreach(var pendingItem in batch)pendingItem.Include=false;
        await BatchWorkAsync(ct=>PreviewFilesAsync([Evidence+"unique.ris"],ct));
        await BatchWorkAsync(CommitFilesAsync);
        Verify((await library.SearchAsync("A Synthetic Reading List")).Length==1 &&
            (await library.SearchAsync(B)).Length==priorCount,"Only checked citation imported");
        BackClick(this,new());
        SettingsClick(this,new());
        await CaptureAsync("settings");
        Appearance.SelectedIndex=1;
        await CaptureAsync("dark");
        Appearance.SelectedIndex=0;
        Motion.IsChecked=false;
        Verify(!Animate,"Motion can be disabled");
        Motion.IsChecked=true;
        await UntilAsync(()=>SettingsPane.ActualWidth>300 && Health.IsVisible);
        Verify(SettingsPane.ActualWidth>300 && Health.IsVisible,"Visible preferences after switching themes");
        BackClick(this,new());
        for(int attempt=0;attempt<4;attempt++){Navigate(1);Navigate(2);}
        ViewReading(this,new());
        Verify(Reading.IsVisible && !BrowserPane.IsVisible && reader.Position.Page==7,"Rapid switching restores reading state");
        await Task.Delay(350);
        await Reader.CoreWebView2.ExecuteScriptAsync("scrollTo(0,120)");
        await Task.Delay(200);
        await Reader.CoreWebView2.ExecuteScriptAsync("""
            (()=>{let t=[...document.querySelectorAll('.textLayer span')].find(s=>s.textContent.includes('Measuring Drift'));
            if(!t)return false;let r=new Range();r.selectNodeContents(t);getSelection().removeAllRanges();getSelection().addRange(r);
            dispatchEvent(new MouseEvent('mouseup'));return true;})()
            """);
        await WaitForReaderAsync("!document.getElementById('selection').hidden");
        Verify(pane==1 && !Side.IsVisible && vm.Query!=B,"Selecting text keeps the reading pane and does not start lookup");
        var checkSearch=Dispatcher.InvokeAsync(async ()=>{
            await UntilAsync(()=>localSearch!=null);
            var dialog=localSearch!;
            try {
                await UntilAsync(()=>dialog.SearchStatus.Text!="正在查找本地文献…");
                var expected=await library.SearchAsync(B);
                Verify(dialog.Term==B && dialog.SearchResults.Items.Count==expected.Length,
                    $"Top local search uses the PDF selection without opening a browser (term: {dialog.Term}, results: {dialog.SearchResults.Items.Count}, expected: {expected.Length})");
                await CaptureDialogAsync(dialog,"local-search");
            } finally { dialog.Close(); }
        }).Task.Unwrap();
        await ShowLocalSearchAsync();
        await checkSearch;
        Verify(pane==1 && browsers.Count==0 && lastLookupTerm==B,"Closing lookup preserves original reading");
        vm.Query=B;vm.Capture(reader.Position);await vm.FindAsync();
        SidePane();
        var position=vm.Origin!.Position;
        ToggleRight(this,new());
        Verify(Reading.IsVisible && !Inspector.IsVisible && !Side.IsVisible,"Hiding lookup returns all available space to PDF");
        ToggleRight(this,new());
        Verify(pane==2 && Side.IsVisible && vm.Query==B && vm.Origin?.Position==position,"Same button restores lookup and return position");
        await CaptureAsync("wide");
        Verify(Provider==Site.Fixture && Providers.IsVisible && Providers.ActualWidth>120,"Browser shortcut displays active provider");
        Verify(await Reader.CoreWebView2.ExecuteScriptAsync("document.getElementById('selection').hidden")=="true","Explicit selection action closes the menu");
        await ReturnAsync();
        Verify(reader.Position.Page==7 && reader.Active==vm.Current!.AttachmentId,"Close lookup without changing the active PDF");
        vm.Capture(reader.Position);
        SidePane();
        await Reader.CoreWebView2.ExecuteScriptAsync("document.querySelector('#links button')?.click()");
        await UntilAsync(()=>vm.Message.Contains("PDF 外链"));
        Verify(true,"PDF link denied");
        if(vm.Selected?.AttachmentId!=null)
        {
            var count=vm.Papers.Length;
            await OpenAsync(vm.Selected);
            await ReturnAsync();
            Verify(reader.Position.Page==7 && reader.Position.Scale==position.Scale && Math.Abs(reader.Position.Y-position.Y)<.01 && browsers.Count==0 && count==1, "Existing B and return, no site, one match");
            vm.Capture(reader.Position);
        }
        SidePane();
        Providers.SelectedValue=Site.Scholar;
        Verify(browsers.Count==0 && vm.Query==B,"Selecting Scholar does not navigate or submit the selected title");
        await CaptureAsync("scholar-entry");
        Providers.SelectedValue=Site.Cnki;
        Verify(browsers.Count==0 && vm.Query==B,"Selecting CNKI does not navigate");
        await CheckWebPaneAsync();
        Providers.SelectedValue=Site.Fixture;
        vm.Query="";
        await OpenHomeAsync();
        await UntilAsync(()=>Browser?.Result=="已打开");
        await Task.Delay(300);
        Verify(Browser?.Result=="已打开","Blocking a fixture subresource does not replace page status");
        Verify(Browser?.View.CoreWebView2.Source=="https://sample.invalid/" && vm.Query=="","Empty local input opens a bare home page");
        vm.Query=B;
        await vm.FindAsync();
        Verify(Browser?.View.CoreWebView2.Source=="https://sample.invalid/","Local lookup leaves the open site unchanged");
        ExpandClick(this,new());
        Verify(WebPanel.IsVisible && localSearch==null,"Expanded browsing has no local search area");
        await CaptureAsync("manual-expanded");
        ExpandClick(this,new());
        await OpenHomeAsync();
        var browser=Browser!;
        await UntilAsync(()=>browser.Result=="已打开");
        await Task.Delay(300);
        var core=browser.View.CoreWebView2;
        Verify(core.Source=="https://sample.invalid/","Only exercise native forms on our local fixture");
        await core.ExecuteScriptAsync("document.querySelector('form button').click()");
        await UntilAsync(()=>core.Source=="https://sample.invalid/?view=sample" && browser.Result=="已打开");
        Verify(vm.Query==B,"A native form navigates inside the pane without local text");
        browser.Back();
        await UntilAsync(()=>core.Source=="https://sample.invalid/" && browser.Result=="已打开");
        DeniedClick(this,new());
        await UntilAsync(()=>browser.Denials>0 && vm.Message.Contains("outside.invalid"));
        Verify(browser.View.CoreWebView2.Source=="https://sample.invalid/" && browser.ResponsesOutsidePolicy==0,"Denied navigation retained sample");
        await CaptureAsync("blocked");
        Verify(!core.Settings.IsWebMessageEnabled && !core.Settings.AreHostObjectsAllowed &&
            !core.Settings.AreDevToolsEnabled && !core.Settings.IsScriptEnabled && !browser.View.AllowExternalDrop,"Restricted side settings");
        // Run only on our own synthetic resource. This does not inspect a real page.
        if(core.Source!="https://sample.invalid/") throw new InvalidOperationException();
        foreach(string action in new[]{"popup","frame","resource","protocol"})
        {
            int prior=browser.Denials;
            string script=action switch
            {
                "popup"=>"document.querySelector('a[target]').click()",
                "frame"=>"document.body.appendChild(document.createElement('iframe')).src='https://outside.invalid/frame'",
                "resource"=>"new Image().src='https://outside.invalid/image'",
                _=>"location.href='workbench-test-denied:sample'"
            };
            await core.ExecuteScriptAsync(script);
            await Task.Delay(350);
            Verify(browser.Denials>prior && browser.ResponsesOutsidePolicy==0 && core.Source=="https://sample.invalid/",action+" denied");
        }
        await core.ExecuteScriptAsync("document.querySelector('iframe')?.remove()");
        var cookies=core.CookieManager;
        var marker=cookies.CreateCookie("test","synthetic","sample.invalid","/");
        cookies.AddOrUpdateCookie(marker);
        Verify((await cookies.GetCookiesAsync(core.Source)).Any(c=>c.Name=="test") &&
            (await Reader.CoreWebView2.CookieManager.GetCookiesAsync(core.Source)).Count==0,"Separate reader and side sessions");
        Width=780; SidePane();
        await CaptureAsync("narrow");
        Width=1440;
        Edit(library.ParseCitation(await File.ReadAllTextAsync(Sample("citation.bib")),Site.Fixture));
        await CaptureAsync("editor");
        await SaveAsync();
        if(duplicate!=null) {await CaptureAsync("duplicate");await SaveAsync(true);}
        for(int i=0;i<2;i++)
        {
            Edit(library.ParseCitation(await File.ReadAllTextAsync(Sample("citation.bib")),Site.Fixture));
            await SaveAsync();
            Verify(duplicate?.Title==B,"BibTeX duplicate "+(i+1));
            await CaptureAsync("duplicate");
            await SaveAsync(true);
        }
        Verify(vm.Selected?.Title==B,"B saved in originating project");
        foreach(string sample in new[]{"login.pdf","broken.pdf","locked.pdf","sample.caj"})
        {
            var rejected=await TransferAsync(library.Import(Sample(sample)),Site.Local);
            Verify(rejected?.Error==(sample switch {"login.pdf"=>Failure.LoginPage,"broken.pdf"=>Failure.InvalidPdf,"locked.pdf"=>Failure.LockedPdf,_=>Failure.UnsupportedFormat}),sample+" "+rejected?.Error);
        }
        var before=vm.Selected!.AttachmentId;
        browser.Preview();
        await Task.Delay(1800);
        Verify((await library.GetAsync(vm.Selected.Id))!.AttachmentId==before,"Preview does not archive");
        Verify(browser.View.CoreWebView2.Source=="https://sample.invalid/preview","Preview navigation observed");
        await CaptureAsync("preview");
        var downloaded=await TransferAsync(browser.ReceiveAsync,Site.Fixture);
        File.AppendAllText(Evidence+"checks.txt",$"Download events={browser.DownloadEvents}, state={downloaded?.State}, code={downloaded?.Error}\n");
        Verify(downloaded?.State==Stage.Complete && browser.DownloadEvents==1,"Exactly one browser download");
        var direct=await TransferAsync(library.OpenLink(new("https://sample.invalid/open"),Site.Fixture,client),Site.Fixture);
        Verify(direct?.State==Stage.Complete,"Authorized synthetic direct full text");
        var item=vm.Selected!;
        Verify(item.AttachmentId!=null && item.Projects.Contains(vm.ProjectId!),"B has readable attachment in project");
        await OpenAsync(item);
        Verify(reader.Pages==9,"Rendered B using stored bytes");
        var time=Stopwatch.StartNew();
        await ReturnAsync();
        Verify(vm.Current?.Title==A && reader.Position.Page==7 && reader.Position.Scale==1.25 &&
            Math.Abs(reader.Position.Y-position.Y)<.01,"One return to A, same scale/offset "+time.ElapsedMilliseconds+"ms y="+position.Y);
        await CaptureAsync("returned");
        Verify(LastCollected.IsVisible,"Return keeps shortcut to saved citation");
        await OpenAsync(vm.Current,new(12,1.25));
        vm.Query="[12]";
        await vm.FindAsync();
        Verify(vm.Message.Contains("引用编号"),"Reference number requires text");
        await OpenAsync(vm.Current,position);
        SidePane(2);
        await CaptureAsync("jobs");
        Verify(TaskPane.ActualWidth>300 && TaskList.Items.Count>0,"Visible task center");
        TaskFilter.SelectedIndex=3;
        Verify(ChosenJob?.State is Stage.Failed or Stage.Cancelled,"Filter retains actual transfer target");
        await CheckPendingReviewAsync();
        TaskFilter.SelectedIndex=0;
        vm.Reset();
        vm.Capture(reader.Position);
        vm.Query="扩散模型评估方法综述";
        Edit(new(vm.Query,Note:"核对版本与来源",Source:Site.Fixture));
        await SaveAsync();
        if(duplicate!=null)await SaveAsync(true);
        var chinese=await TransferAsync(library.Import(Sample("D/paper.pdf")),Site.Local);
        Verify(chinese?.State==Stage.Complete && vm.Selected?.Fields.Note=="核对版本与来源" && vm.Selected?.Fields.Doi=="","D + note + local PDF");
        await ReturnAsync();
        await DesktopTransferChecksAsync();
        await browser.StopAsync(true);
        browsers.Remove(Site.Fixture);
        Verify((await library.SearchAsync(B)).Length==1,"Clear fixture profile retains library");
        await CheckOrganizationAsync();
        await CheckReadingToolsAsync();
        await CheckNewWorkflowAsync();
        await CheckBrowserFilesAsync();
        foreach(var tab in readingTabs.Where(t=>t.Paper.AttachmentId!=vm.Current?.AttachmentId).ToArray())
            await CloseReadingTabAsync(tab);
        var first=vm.Current!;
        await OpenAsync(first,new(7,1.25));
        var second=(await library.SearchAsync(B)).Single();
        await OpenAsync(second,new(3,1));
        var firstTab=readingTabs.Single(t=>t.Paper.AttachmentId==first.AttachmentId);
        var secondTab=readingTabs.Single(t=>t.Paper.AttachmentId==second.AttachmentId);
        Verify(readingTabs.Count==2 && PdfTabs.Children.Count==2,"Two PDF tabs have independent close buttons");
        await CaptureAsync("pdf-tabs");
        var firstControls=(System.Windows.Controls.StackPanel)firstTab.Element!.Child;
        ((System.Windows.Controls.Button)firstControls.Children[0]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        await UntilAsync(()=>!opening && vm.Current?.AttachmentId==first.AttachmentId);
        Verify(reader.Position.Page==7 && reader.Position.Scale==1.25,"Switching tabs restores first PDF position");
        await OpenAsync(second);
        Verify(readingTabs.Count==2 && reader.Position.Page==3,"Opening an existing PDF activates its tab without duplication");
        firstControls=(System.Windows.Controls.StackPanel)firstTab.Element!.Child;
        ((System.Windows.Controls.Button)firstControls.Children[1]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        await UntilAsync(()=>readingTabs.Count==1 && !closingTab);
        Verify(vm.Current?.AttachmentId==second.AttachmentId && reader.Position.Page==3,"Closing inactive PDF leaves current PDF unchanged");
        await OpenAsync(first);
        var active=readingTabs.Single(t=>t.Paper.AttachmentId==first.AttachmentId);
        var activeControls=(System.Windows.Controls.StackPanel)active.Element!.Child;
        ((System.Windows.Controls.Button)activeControls.Children[1]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        await UntilAsync(()=>!closingTab && readingTabs.Count==1 && vm.Current?.AttachmentId==second.AttachmentId);
        Verify(reader.Position.Page==3 && (await library.GetAsync(first.Id))!=null,"Closing active PDF selects remaining tab without deleting paper");
        await CheckPdfKeysAsync();
        Verify(pane==0 && vm.Current==null && reader.Active=="" && readingTabs.Count==0,"Closing final PDF returns to library");
        await OpenAsync((await library.GetAsync(first.Id))!);
        Verify(reader.Position.Page==7 && reader.Position.Scale==1.25,"Reopening closed PDF restores position");
        await ProtectionChecksAsync();
        Close();
    }
    private async Task ProtectionChecksAsync()
    {
        SettingsClick(this,new());
        string root=Directory.CreateDirectory(Path.Combine(Path.GetFullPath(Evidence),Keys.New())).FullName;
        Verify(!await CreateBackupAsync(library.Paths.Library) && protection==null && Body.IsEnabled,"Reject a backup inside live library");
        Verify(await CreateBackupAsync(root),"Save notes and back up current sample");
        string source=Directory.GetDirectories(root,"备份-*").Single();
        File.WriteAllText(Evidence+"backup.txt",source);
        await CheckInvalidCopiesAsync(root);
        Verify(await VerifyBackupAsync(source),"Verify archived database and objects");
        Verify(await RestoreBackupAsync(source,root) && ActivateLibrary.Visibility==Visibility.Visible,"Restore into a new directory and preview");
        var preview=restoredLibrary!;
        File.WriteAllText(Evidence+"restored.txt",preview.Directory);
        Verify(preview.Snapshot.Papers==(await library.ListAsync(false)).Length && preview.Snapshot.Trashed==(await library.ListAsync(true)).Length &&
            preview.Directory!=library.Paths.Library,"Compare restored counts before switching");
        Width=1440;Height=810;
        BackupPanel.BringIntoView();
        await CaptureAsync("protection");
        Verify(await QueueLibraryAsync(preview),"Queue verified sample for offline restart");
    }

    private async Task CheckInvalidCopiesAsync(string parent)
    {
        foreach(var (fault,hint) in new[]{("missing","缺少"),("fingerprint","指纹"),("path","路径"),("schema","版本较新")})
        {
            // Faults are confined to fresh, private smoke copies. Never edit an existing backup.
            var copy=await library.BackupAsync(parent);
            string manifest=Path.Combine(copy.Directory,"manifest.json");
            var json=System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(manifest))!;
            string file=Directory.GetFiles(copy.Directory,"*.pdf",SearchOption.AllDirectories).First();
            switch(fault)
            {
                case "missing": File.Move(file,file+".missing");break;
                case "fingerprint": using(var stream=File.OpenWrite(file))stream.WriteByte(0);break;
                case "path": json["Data"]!["Files"]![0]!["Path"]="../outside.pdf";break;
                case "schema": json["Schema"]=999;break;
            }
            await File.WriteAllTextAsync(manifest,json.ToJsonString());
            Verify(!await RestoreBackupAsync(copy.Directory,parent) && ProtectionResult.Text.Contains(hint) &&
                ActivateLibrary.Visibility==Visibility.Collapsed && (await library.ListAsync(false)).Length==copy.Papers,
                "Reject invalid restore and keep original library: "+fault);
        }
    }
}
