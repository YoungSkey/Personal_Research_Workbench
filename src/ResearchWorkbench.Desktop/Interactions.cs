using Microsoft.Win32;
using System.Windows.Controls;
using System.Windows.Input;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private void ProviderChanged(object s,SelectionChangedEventArgs e)
    {
        if(WebPanel==null)return;
        foreach(var b in browsers.Values) b.View.Visibility=b==Browser?Visibility.Visible:Visibility.Collapsed;
        HomePanel.Visibility=Browser==null?Visibility.Visible:Visibility.Collapsed;
        WebLabel.Text=Provider==Site.Fixture?"受控样例":"网页 · "+(Browser?.Result??"手动浏览");
        AddressBar.Visibility=Visibility.Visible;
        AddressBox.Text=Browser?.Address??"";
        UpdateArxivButton();
        if(Browser==null && policy.CanBrowse(Provider))
        {
            try {AddressBox.Text=policy.HomePage(Provider).AbsoluteUri;}
            catch(WorkbenchException ex) when(ex.Code==Failure.PolicyDenied) { vm.Message="快捷入口不可用，可手动输入网址。"; }
        }
        FixtureActions.Visibility=Provider==Site.Fixture && Browser!=null?Visibility.Visible:Visibility.Collapsed;
        vm.Host=Browser?.Host??"未连接";
        WebHelp.Text=Provider switch
        {
            Site.Fixture=>"点“打开首页”查看离线样例。也可直接输入网址，点“前往”切换到已启用的网页会话。",
            Site.Cnki=>"点“打开首页”进入知网，也可以输入其他网址，按回车访问。",
            _=>"点“打开首页”进入 Google Scholar，或输入任意网址。请在网页里手动搜索，本地检索词不会自动发送。"
        };
    }
    private void Shortcut(object sender,RoutedEventArgs e)
    {
        Providers.SelectedValue=sender==DemoShortcut?Site.Fixture:sender==ScholarShortcut?Site.Scholar:Site.Cnki;
        OpenBrowser(null);
    }
    private async Task<SiteBrowser> GetBrowserAsync(Site site)
    {
        if(runtime==null) throw new WorkbenchException(Failure.RuntimeMissing);
        if(!policy.Enabled(site)) throw new WorkbenchException(Failure.PolicyDenied);
        if(!browsers.TryGetValue(site,out var browser))
        {
            browser=new(site,library.Paths.Profile(site.ToString()),policy,audit,site==Site.Fixture?demo:null);
            browsers.Add(site,browser);
            if(policy.CanBrowse(site))browser.OfferPaperAsync=(host,receive)=>OfferBrowserPdfAsync(browser,host,receive);
            browser.Notice+=message=>{if(Provider==site)vm.Message=message;};
            browser.HostChanged+=host=>
            {
                if(Provider!=site) return;
                vm.Host=string.IsNullOrWhiteSpace(host)?"正在连接":host;
                if(site!=Site.Fixture) WebLabel.Text="网页 · "+browser.Result;
                UpdateArxivButton();
            };
            browser.AddressChanged+=value=>{if(Provider==site && site!=Site.Fixture && !AddressBox.IsKeyboardFocusWithin)AddressBox.Text=value;};
            browser.Selected+=title=>
            {
                if(Browser!=browser || !BrowserContext)return;
                var source=browser.Source;
                var address=browser.Address;
                Dispatcher.BeginInvoke(()=>
                {
                    if(Browser!=browser || !BrowserContext || browser.Address!=address)return;
                    Edit(new(title,Source:source));
                    TitleEdit.Focus();
                });
            };
            WebPanel.Children.Add(browser.View);
            try {await browser.InitializeAsync();}
            catch {browsers.Remove(site);WebPanel.Children.Remove(browser.View);browser.View.Dispose();throw;}
        }
        return browser;
    }
    private async Task OpenHomeAsync(Uri? address=null)
    {
        Site site=Provider;
        vm.Capture(reader.Position,LibraryBrowserVisible);
        var browser=await GetBrowserAsync(site);
        if(Provider!=site || !policy.Enabled(site))return;
        HomePanel.Visibility=Visibility.Collapsed;
        FixtureActions.Visibility=Show(site==Site.Fixture);
        vm.Message=site==Site.Fixture?"受控样例 · 选中页面题名后右键收录。":"请在原站搜索框中输入或粘贴检索词，由你提交。";
        browser.View.Focus();
        if(address==null) browser.OpenHome();
        else browser.Navigate(address);
    }
    private void OpenHomeClick(object s,RoutedEventArgs e)=>OpenBrowser(null);
    private void AddressKey(object s,KeyEventArgs e)
    {
        if(e.Key!=Key.Enter || e.IsRepeat) return;
        e.Handled=true;
        AddressClick(s,e);
    }
    private void AddressClick(object s,RoutedEventArgs e)
    {
        var address=BrowserNavigation.ParseAddress(AddressBox.Text);
        if(address==null)
        {
            vm.Message="请输入 HTTP 或 HTTPS 网址。检索词请在网站内输入。";
            return;
        }
        if(!policy.CanBrowse(Provider))
        {
            Site site=policy.CanBrowse(Site.Cnki)?Site.Cnki:Site.Scholar;
            if(!policy.CanBrowse(site)){vm.Message="请先在设置启用一个浏览器入口。";return;}
            Providers.SelectedValue=site;
            AddressBox.Text=address.AbsoluteUri;
        }
        OpenBrowser(address);
    }
    private void OpenBrowser(Uri? address)=>Run(async ()=>{
        if(!OpenHomeButton.IsEnabled)return;
        OpenHomeButton.IsEnabled=GoButton.IsEnabled=false;
        try { await OpenHomeAsync(address); }
        finally { OpenHomeButton.IsEnabled=GoButton.IsEnabled=true; }
    });
    private void CopyClick(object s,RoutedEventArgs e)=>Run(()=>{
        if(Terms.CanSearch(vm.Query)) {Clipboard.SetText(vm.Query);vm.Message="已复制。请在原站搜索框中粘贴。";}
        else vm.Message="没有可复制的题名或 DOI，可直接在原站输入。";
        return Task.CompletedTask;
    });
    private void GoBack(object s,RoutedEventArgs e)=>Browser?.Back();
    private void GoForward(object s,RoutedEventArgs e)=>Browser?.Forward();
    private void Reload(object s,RoutedEventArgs e)=>Browser?.Refresh();
    private void PreviewClick(object s,RoutedEventArgs e)
    {
        if(Browser==null){vm.Message="请先打开受控样例。";return;}
        Browser.Preview();
    }
    private void DeniedClick(object s,RoutedEventArgs e)
    {
        if(Browser==null) {vm.Message="请先打开受控样例。";return;}
        Browser.View.CoreWebView2.Navigate("https://outside.invalid/paper");
    }
    private async Task StopSiteAsync(Site site,bool clear)
    {
        if(clear && MessageBox.Show(this,"清除该入口下所有网站的浏览数据与会话？不会删除收藏。","退出站点",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
        if(!browsers.Remove(site,out var browser) && clear && Directory.Exists(library.Paths.Profile(site.ToString())))
        {
            browser=new(site,library.Paths.Profile(site.ToString()),policy,audit,null);
            WebPanel.Children.Add(browser.View);
            await browser.InitializeAsync();
        }
        if(browser!=null)
        {
            await browser.StopAsync(clear);
            WebPanel.Children.Remove(browser.View);
        }
        if(Provider==site) {HomePanel.Visibility=Visibility.Visible;vm.Host="未连接";WebLabel.Text="网页 · 手动浏览";AddressBox.Clear();UpdateArxivButton();}
        vm.Message=clear?"已清除该入口的浏览数据，收藏未改动。":"已停用该入口并关闭会话。";
    }
    private void EnabledClick(object s,RoutedEventArgs e)=>Run(async ()=>{
        var key=s==Scholar?Site.Scholar:Site.Cnki;
        bool enabled=((CheckBox)s).IsChecked==true;
        policy.Enable(key,enabled);
        UpdateShortcuts();
        if(!enabled) await StopSiteAsync(key,false);
        await File.WriteAllLinesAsync(SettingsFile,new[]{Site.Scholar,Site.Cnki}.Where(k=>!policy.Enabled(k)).Select(k=>k.ToString()));
    });
    private void ClearScholar(object s,RoutedEventArgs e)=>Run(()=>StopSiteAsync(Site.Scholar,true));
    private void ClearCnki(object s,RoutedEventArgs e)=>Run(()=>StopSiteAsync(Site.Cnki,true));

    private Transfer? ChosenJob=>(TaskList.SelectedItem as JobLine)?.Job;
    private async Task<Transfer?> TransferAsync(DeliverFile deliver,Site source,Transfer? pending=null,Transfer? retry=null,
        AttachmentChoice? choice=null)
    {
        RequireReader();
        if(choice==null && vm.Selected==null){vm.Message="请先保存题录或选择目标论文。";return null;}
        choice??=AttachmentChoice.Capture(vm.Selected!,vm.ProjectId,vm.Origin?.ContextId);
        var target=choice.Target;
        if(running.ContainsKey(target.PaperId)) {vm.Message="当前论文正在接收，请在任务中查看。";return null;}
        using var cancel=new CancellationTokenSource();
        running.Add(target.PaperId,cancel);
        try
        {
            vm.Message="正在接收并检查首页 · "+choice.Title;
            var work=pending==null?
                library.AcceptAsync(new(Keys.New(),target,source,choice.ContextId,retry?.Id),deliver,validator.InspectAsync,cancel.Token):
                library.ConfirmAsync(Keys.New(),pending.Id,target,validator.InspectAsync,cancel.Token);
            while(!work.IsCompleted)
            {
                await Task.WhenAny(work,Task.Delay(350));
                if(!work.IsCompleted) await vm.RefreshJobsAsync();
            }
            var job=await work;
            await vm.RefreshAsync(vm.Selected?.Id);
            await ReloadCatalogAsync(pane==0?SelectedPaper?.Id:target.PaperId);
            vm.Message=job.State==Stage.Complete?(job.Reused?"已复用本地文件 · ":"已保存到本地 · ")+choice.Title:
                WorkspaceModel.Explain(job.Error??Failure.WriteFailed);
            audit.Record(job.State==Stage.Complete?EventName.Saved:EventName.Error,job.Error,job.Source,Guid.Parse(job.Id));
            if(job.State==Stage.Complete && pending!=null && pane==4)
            {
                TaskFilter.SelectedIndex=4;
                RenderJobs();
                TaskList.SelectedItem=TaskList.Items.Cast<JobLine>().FirstOrDefault(row=>row.Job.Id==job.Id);
                if(TaskList.SelectedItem!=null)TaskList.ScrollIntoView(TaskList.SelectedItem);
            }
            if(job.State==Stage.Pending && (BrowserContext || pane==4) && choice.ContextId==vm.Origin?.ContextId)
                ShowPending(job.Id);
            return job;
        }
        finally { running.Remove(target.PaperId); }
    }
    private void ImportClick(object s,RoutedEventArgs e)=>Run(async ()=>{
        if(!BrowserContext && (pane==0 || pane==1)) {AttachSelected(s,e);return;}
        var retry=pane==4 && ChosenJob?.State is Stage.Cancelled or Stage.Failed?ChosenJob:null;
        if(pane==4 && retry==null){vm.Message="请先选择失败或取消的任务。";return;}
        await ChooseLocalAttachmentAsync(retry);
    });
    private void DownloadClick(object s,RoutedEventArgs e)=>Run(async ()=>{
        if(Browser==null || Provider!=Site.Fixture){vm.Message="请先打开受控样例并核对目标。";return;}
        await TransferAsync(Browser.ReceiveAsync,Site.Fixture);
    });
    private void DirectClick(object s,RoutedEventArgs e)=>Run(()=>TransferAsync(library.OpenLink(new("https://sample.invalid/open"),Site.Fixture,client),Site.Fixture));
    private void RefreshClick(object s,RoutedEventArgs e)=>Run(vm.RefreshJobsAsync);
    private void CancelClick(object s,RoutedEventArgs e)
    {
        if(ChosenJob is {State:Stage.Queued or Stage.Receiving or Stage.Validating} job &&
            running.TryGetValue(job.PaperId??BrowserTransfer,out var cancel))cancel.Cancel();
        else vm.Message="请选择正在接收的任务。";
    }
    private void LocateClick(object s,RoutedEventArgs e)=>Run(async ()=>{
        if(ChosenJob?.PaperId is string id && await library.GetAsync(await library.ResolveAsync(id)) is PaperView p)
        {vm.Query=p.Title;await vm.RefreshAsync(p.Id);await LocateSearchResultAsync(p);if(p.Id!=id)vm.Message="原条目已合并，请核对新的文件归属。";}
        else vm.Message="请选中目标仍存在的任务。";
    });
    private void ConfirmClick(object s,RoutedEventArgs e)
    {
        if(ChosenJob is not {State:Stage.Pending} job){vm.Message="请先选择一项待确认任务。";return;}
        Run(()=>ReviewPendingAsync(job));
    }
}
