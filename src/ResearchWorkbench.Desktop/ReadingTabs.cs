using System.Windows.Controls;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private sealed class ReadingTab(PaperView paper,Position position)
    {
        public PaperView Paper {get;set;}=paper;
        public Position Position {get;set;}=position;
        public Border? Element {get;set;}
    }

    private readonly List<ReadingTab> readingTabs=[];
    private bool closingTab;

    private void CloseActiveReadingTab()
    {
        if(pane!=1 || opening || closingTab || vm.Current==null || protection!=null)return;
        var active=readingTabs.FirstOrDefault(t=>t.Paper.AttachmentId==vm.Current.AttachmentId);
        if(active!=null)Run(()=>CloseReadingTabAsync(active));
    }

    private void RegisterReadingTab(PaperView paper,Position position)
    {
        var tab=readingTabs.FirstOrDefault(t=>t.Paper.AttachmentId==paper.AttachmentId);
        if(tab==null){tab=new(paper,position);readingTabs.Add(tab);}
        else {tab.Paper=paper;tab.Position=position;}
        RenderReadingTabs();
    }

    private void RenderReadingTabs()
    {
        if(PdfTabs==null)return;
        PdfTabs.Children.Clear();
        foreach(var tab in readingTabs)
        {
            var title=new Button
            {
                Style=(Style)FindResource("Flat"),
                Content=new TextBlock{Text=tab.Paper.Title,MaxWidth=155,TextTrimming=System.Windows.TextTrimming.CharacterEllipsis},
                ToolTip=tab.Paper.Title,
                Padding=new Thickness(9,5,4,5)
            };
            System.Windows.Automation.AutomationProperties.SetName(title,"打开论文 "+tab.Paper.Title);
            title.Click+=(_,_)=>Run(()=>ActivateReadingTabAsync(tab));
            var close=new Button
            {
                Style=(Style)FindResource("Icon"),
                Content="Close",ContentTemplate=(DataTemplate)FindResource("IconContent"),
                ToolTip="关闭 "+tab.Paper.Title,
                Width=30,Height=32
            };
            System.Windows.Automation.AutomationProperties.SetName(close,"关闭论文 "+tab.Paper.Title);
            close.Click+=(_,_)=>Run(()=>CloseReadingTabAsync(tab));
            var row=new StackPanel{Orientation=Orientation.Horizontal};
            row.Children.Add(title);
            row.Children.Add(close);
            var border=new Border{Child=row,CornerRadius=new CornerRadius(5),Margin=new Thickness(2,5,0,1)};
            tab.Element=border;
            PdfTabs.Children.Add(border);
        }
        HighlightReadingTabs();
        PdfTabsScroll.Visibility=Show(readingTabs.Count>0);
    }

    private void HighlightReadingTabs()
    {
        foreach(var tab in readingTabs)
        {
            if(tab.Element==null)continue;
            if(pane==1 && vm.Current?.AttachmentId==tab.Paper.AttachmentId)
                tab.Element.SetResourceReference(BackgroundProperty,"Surface");
            else tab.Element.ClearValue(BackgroundProperty);
        }
    }

    private async Task ActivateReadingTabAsync(ReadingTab tab)
    {
        if(!readingTabs.Contains(tab) || closingTab)return;
        if(!opening && vm.Current?.AttachmentId==tab.Paper.AttachmentId)
        {
            ViewReading(this,new());
            return;
        }
        var paper=await library.GetAsync(await library.ResolveAsync(tab.Paper.Id));
        if(paper==null){vm.Message="论文已移走，请在文献库中查看。";return;}
        var version=(await library.VersionsAsync(paper.Id)).FirstOrDefault(v=>v.Id==tab.Paper.AttachmentId);
        if(version==null || !version.Available){vm.Message="PDF 已缺失或损坏，请在文件与版本中重新定位。";return;}
        await OpenAsync(paper with {AttachmentId=version.Id,Last=tab.Position,Pages=version.Pages,Bytes=version.Bytes},tab.Position);
        if(vm.Current?.AttachmentId==version.Id)
            VersionLabel.Text=version.Role=="Supplement"?"补充材料":VersionName(version.Label);
    }

    private async Task CloseReadingTabAsync(ReadingTab tab)
    {
        if(closingTab || !readingTabs.Contains(tab))return;
        if(reader.HasEditor && vm.Current?.AttachmentId==tab.Paper.AttachmentId){ShowEditingMark();return;}
        closingTab=true;
        bool active=vm.Current?.AttachmentId==tab.Paper.AttachmentId;
        int index=readingTabs.IndexOf(tab);
        try
        {
            if(active)
            {
                ++openRequest;
                await renderGate.WaitAsync();
                try
                {
                    await FlushNotesAsync();
                    await RememberAsync();
                    await reader.CloseAsync();
                    vm.Current=null;
                    vm.DocumentTitle="文献库";
                    Reader.Visibility=Visibility.Hidden;
                    excerpt=null;
                }
                finally {renderGate.Release();}
            }
            if(vm.Origin?.Original?.AttachmentId==tab.Paper.AttachmentId)vm.Reset();
            readingTabs.Remove(tab);
            RenderReadingTabs();
            if(active && readingTabs.Count>0)
            {
                var next=readingTabs[Math.Min(index,readingTabs.Count-1)];
                closingTab=false;
                await ActivateReadingTabAsync(next);
            }
            else if(active)
            {
                vm.Reset();
                notes=false;
                Navigate(0);
                await ReloadCatalogAsync();
                Local.Focus();
            }
            vm.Message="已关闭 PDF，阅读进度已保存。";
        }
        finally {closingTab=false;}
    }

    private async Task ForgetPaperTabsAsync(string id)
    {
        foreach(var tab in readingTabs.Where(t=>t.Paper.Id==id).ToArray())
            await CloseReadingTabAsync(tab);
    }

    private async Task RefreshReadingTabsAsync()
    {
        foreach(var tab in readingTabs.ToArray())
        {
            string id=await library.ResolveAsync(tab.Paper.Id);
            var paper=await library.GetAsync(id);
            if(paper==null){readingTabs.Remove(tab);continue;}
            tab.Paper=paper with {AttachmentId=tab.Paper.AttachmentId,Last=tab.Position,
                Pages=tab.Paper.Pages,Bytes=tab.Paper.Bytes};
        }
        RenderReadingTabs();
    }
}
