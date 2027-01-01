using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    // 0 library, 1 reading, 2 lookup/browser, 3 citation, 4 tasks, 5 settings, 6 import
    private int toolParent,editParent;
    private bool singleDetail,singleNav,outlineHidden,configuring=true,notes;
    private bool inspectorHidden,resumeBrowser,libraryBrowser;
    private bool LibraryBrowserVisible=>pane==0 && libraryBrowser;
    private bool BrowserContext=>pane==2 || LibraryBrowserVisible;
    private void CloseLibraryBrowser()
    {
        libraryBrowser=false;vm.Reset();singleNav=false;singleDetail=ActualWidth<960;
        if(inspectorHidden){inspectorHidden=false;SavePreferences();}
        Layout();RefreshInspector();
        if(LibraryPanel.IsVisible)Local.Focus();
    }
    private readonly SemaphoreSlim preferenceGate=new(1);
    private const double DefaultSidebar=280;
    private double sidebar=DefaultSidebar,detailWidth=320,webFraction=.44;
    private bool Animate=>Motion.IsChecked==true && SystemParameters.ClientAreaAnimation;
    private string Preferences=>Path.Combine(library.Paths.Home,"appearance.txt");
    private static Visibility Show(bool yes)=>yes?Visibility.Visible:Visibility.Collapsed;

    private void ConfigureShell()
    {
        vm.PropertyChanged+=(_,args)=>{
            if(args.PropertyName==nameof(vm.Jobs))RenderJobs();

        };
        LibraryPanel.SizeChanged+=(_,e)=>{
            double width=e.NewSize.Width;
            TagHeader.Visibility=Show(width>=730);
            FullHeader.Visibility=Show(width>=580);
            FilterButton.Visibility=Visibility.Visible;
            CountLabel.Visibility=Show(width>=670);
            UpdateTitleWidth();
            NavToggle.Visibility=Show(ActualWidth<1280 || outlineHidden);
            CompactDetails.Visibility=Show(!LibraryBrowserVisible && (!Inspector.IsVisible || ActualWidth<960));
        };
        Reading.SizeChanged+=(_,e)=>{
            bool wrap=e.NewSize.Width<772;
            VersionLabel.Visibility=Show(wrap && e.NewSize.Width>=530 || e.NewSize.Width>=862);
            Grid.SetRow(ReaderTools,wrap?1:0);
            Grid.SetColumn(ReaderTools,wrap?0:2);
            Grid.SetColumnSpan(ReaderTools,wrap?3:1);
        };
        Layout();
    }
    private void UpdateTitleWidth()
    {
        double width=LibraryPanel.ActualWidth;
        LibraryTitle.MaxWidth=filter=="project"?Math.Max(120,width-106):width<610?90:176;
    }

    private async Task LoadPreferencesAsync()
    {
        var options=File.Exists(Preferences)?await File.ReadAllLinesAsync(Preferences):[];
        Appearance.SelectedIndex=int.TryParse(options.FirstOrDefault(),out var n) && n is >=0 and <=2?n:0;
        Motion.IsChecked=options.ElementAtOrDefault(1)!="off";
        WindowFrame.MotionEnabled=Motion.IsChecked==true;
        reader.Continuous=options.ElementAtOrDefault(2)=="continuous";
        inspectorHidden=options.ElementAtOrDefault(3)=="hidden";
        if(int.TryParse(options.ElementAtOrDefault(4),out var width))detailWidth=Math.Clamp(width,292,720);
        if(int.TryParse(options.ElementAtOrDefault(5),out var ratio))webFraction=Math.Clamp(ratio,1,999)/1000d;
        if(int.TryParse(options.ElementAtOrDefault(6),out var savedWidth))sidebar=Math.Clamp(savedWidth,220,420);
        collapsedProjects.Clear();
        if(options.ElementAtOrDefault(7)==library.LibraryId)collapsedProjects.UnionWith(options.Skip(8));
        Highlight(ContinuousTool,reader.Continuous);
        configuring=false;
        App.ApplyAppearance(Appearance.SelectedIndex);
        Layout();
    }
    private void SavePreferences()
    {
        if(configuring)return;
        string[] settings=[Appearance.SelectedIndex.ToString(),Motion.IsChecked==true?"on":"off",
            reader.Continuous?"continuous":"single",inspectorHidden?"hidden":"visible",
            Math.Round(detailWidth).ToString(),Math.Round(webFraction*1000).ToString(),
            Math.Round(sidebar).ToString(),library.LibraryId,..collapsedProjects.Order()];
        Run(async ()=>{
            await preferenceGate.WaitAsync();
            try {await File.WriteAllLinesAsync(Preferences,settings);}
            finally {preferenceGate.Release();}
        });
    }
    private void AppearanceChanged(object s,SelectionChangedEventArgs e)
    {
        if(configuring)return;
        App.ApplyAppearance(Appearance.SelectedIndex);
        _=reader.SetAppearanceAsync(App.IsDark,Motion.IsChecked!=true);
        SavePreferences();
    }
    private void MotionChanged(object s,RoutedEventArgs e)
    {
        WindowFrame.MotionEnabled=Motion.IsChecked==true;
        _=reader.SetAppearanceAsync(App.IsDark,Motion.IsChecked!=true);
        SavePreferences();
    }
    private void UpdateShortcuts()
    {
        DemoShortcut.Visibility=Show(demo!=null);
        ScholarShortcut.IsEnabled=policy.Enabled(Site.Scholar);
        CnkiShortcut.IsEnabled=policy.Enabled(Site.Cnki);
    }
    private void MinimizeClick(object s,RoutedEventArgs e)=>SystemCommands.MinimizeWindow(this);
    private void MaximizeClick(object s,RoutedEventArgs e)
    {
        if(WindowState==WindowState.Maximized)SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }
    private void WindowStateChanged(object? s,EventArgs e)
    {
        bool max=WindowState==WindowState.Maximized;
        Maximize.Content=max?"Restore":"Maximize";
        Root.Margin=new Thickness(max?8:12);
    }
    private void CloseClick(object s,RoutedEventArgs e)=>Close();
    private void SettingsClick(object s,RoutedEventArgs e)=>Navigate(5);
    private void JobsClick(object s,RoutedEventArgs e){Navigate(4);Run(vm.RefreshJobsAsync);}
    private void BackClick(object s,RoutedEventArgs e)
    {
        if(pane==3 && saving)return;
        if(pane==3){Navigate(editParent);revising=null;batchManual=false;}
        else if(LibraryBrowserVisible){CloseLibraryBrowser();return;}
        else if(pane>=4)Navigate(toolParent);
        else if(singleDetail || singleNav){singleDetail=singleNav=false;Layout();}
        else if(pane==2 || vm.Origin!=null)ReturnClick(s,e);
        else if(pane==0)LibraryQuery="";
        if(pane==0 && !LibraryBrowserVisible)vm.Reset();
    }
    private void ViewReading(object s,RoutedEventArgs e)
    {
        if(vm.Current==null)return;
        if(vm.Origin?.Original?.Id==vm.Current.Id)vm.Reset();
        notes=true;
        Navigate(1);
        Reader.Focus();
    }
    private void ToggleNavigation(object s,RoutedEventArgs e)
    {
        if(pane==2 && vm.Current!=null)Navigate(1);
        if(LibraryBrowserVisible && ActualWidth<960){vm.Message="关闭浏览器后可展开课题导航。";return;}
        if(ActualWidth<1280){singleNav=!singleNav;singleDetail=false;}
        else outlineHidden=!outlineHidden;
        Layout();
    }
    private void SplitterReleased(object s,DragCompletedEventArgs e)
    {
        if(s==LeftSplit)RememberLeftWidth();
        else RememberRightWidth();
    }
    private void RememberLeftWidth()
    {
        if(!LeftSplit.IsVisible)return;
        sidebar=Math.Clamp(LeftWidth.ActualWidth,220,420);
        SavePreferences();
    }
    private void ResetLeftWidth(object s,MouseButtonEventArgs e)
    {
        e.Handled=true;
        sidebar=DefaultSidebar;
        Layout();
        SavePreferences();
    }
    private void RememberRightWidth()
    {
        if(!RightSplit.IsVisible || Body.ActualWidth<=0)return;
        if(BrowserContext || pane==3)webFraction=RightWidth.ActualWidth/Body.ActualWidth;
        else detailWidth=RightWidth.ActualWidth;
        SavePreferences();
    }
    private void SplitterKeyUp(object s,KeyEventArgs e)
    {
        if(e.Key is not (Key.Left or Key.Right))return;
        if(s==LeftSplit)RememberLeftWidth();else RememberRightWidth();
    }
    private void ResetRightWidth(object s,MouseButtonEventArgs e)
    {
        e.Handled=true;
        if(BrowserContext || pane==3)webFraction=.44;
        else detailWidth=320;
        Layout();
        SavePreferences();
    }
    private void ToggleRight(object s,RoutedEventArgs e)
    {
        if(LibraryBrowserVisible){CloseLibraryBrowser();return;}
        if(pane==2)
        {
            Navigate(vm.Current==null?0:1,true);
        }
        else if(resumeBrowser)Navigate(2);
        else if(pane is 0 or 1)
        {
            if(ActualWidth<960){singleDetail=!singleDetail;singleNav=false;}
            else {inspectorHidden=!inspectorHidden;singleDetail=false;SavePreferences();}
            Layout();
            if(Inspector.IsVisible)RefreshInspector();
        }
        if(Reading.IsVisible)Reader.Focus();
    }
    private void KeyPressed(object s,KeyEventArgs e)
    {
        if(e.Key==Key.ImeProcessed)return;
        if(projectPress!=null && e.Key==Key.Escape){CancelProjectDrag();e.Handled=true;return;}
        if(dragCandidate!=null && e.Key==Key.Escape){CancelPaperDrag();e.Handled=true;return;}
        if(protection!=null)
        {
            if(e.Key==Key.Escape)CancelProtection(s,e);
            e.Handled=true;
            return;
        }
        if(e.Key==Key.Escape && pane is 1 or 2 && activeTool!=""){reader.Tool("");e.Handled=true;return;}
        if(e.Key==Key.Escape){BackClick(s,e);e.Handled=true;}
        else if(e.Key==Key.F6)
        {
            if(pane==0 && vm.Current!=null)ViewReading(s,e);
            else if(pane is 0 or 1)ShowSide(s,e);
            else ShowLibrary(s,e);
            e.Handled=true;
        }
        else if(Keyboard.Modifiers==ModifierKeys.Control && e.Key is Key.L or Key.K or Key.O or Key.S or Key.F or Key.W)
        {
            if(e.IsRepeat){e.Handled=true;return;}
            switch(e.Key)
            {
                case Key.L when !InTrash:
                    ShowSide(s,e);AddressBox.Focus();AddressBox.SelectAll();break;
                case Key.K:
                    LocalSearchClick(s,e);break;
                case Key.O when InTrash:break;
                case Key.O when pane!=3:
                    if(pane!=6)BatchClick(s,e);
                    if(pane==6)PickFiles(s,e);
                    break;
                case Key.S when Notes.IsVisible && !InTrash: SaveNoteClick(s,e);break;
                case Key.F when pane==0:
                    LocalSearchClick(s,e);break;
                case Key.F when pane==1 && Reader.IsVisible: FindInPdf(s,e);break;
                case Key.W when pane==1: CloseActiveReadingTab();break;
                default:return;
            }
            e.Handled=true;
        }
    }
    private void Resize(object s,SizeChangedEventArgs e)=>Layout();
    private void ExpandClick(object s,RoutedEventArgs e){expanded=!expanded;Navigate(2);}
    private static void Highlight(Button tab,bool on,bool page=false)
    {
        if(on)
        {
            tab.SetResourceReference(BackgroundProperty,page?"Surface":"Tint");
            tab.SetResourceReference(ForegroundProperty,"Link");
            tab.FontWeight=FontWeights.SemiBold;
        }
        else {tab.ClearValue(BackgroundProperty);tab.ClearValue(ForegroundProperty);tab.ClearValue(FontWeightProperty);}
    }
    private void Fade(FrameworkElement element,int duration=165,double offset=0)
    {
        if(!Animate || !IsLoaded || !element.IsVisible)return;
        var ease=new CubicEase{EasingMode=EasingMode.EaseOut};
        var time=TimeSpan.FromMilliseconds(duration);
        element.BeginAnimation(OpacityProperty,new DoubleAnimation(.25,1,time){EasingFunction=ease,FillBehavior=FillBehavior.Stop});
        if(offset==0)return;
        var slide=new TranslateTransform();
        element.RenderTransform=slide;
        slide.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(offset,0,time){EasingFunction=ease,FillBehavior=FillBehavior.Stop});
    }
    private void Navigate(int next,bool hideBrowser=false)
    {
        resumeBrowser=hideBrowser;
        int old=pane;
        if(next!=1)openRequest++;
        bool visible=Reading.IsVisible;
        double center=LeftWidth.ActualWidth+MiddleWidth.ActualWidth/2;
        if(next>=4 && old<4 && !(old==3 && editParent==next))toolParent=old;
        if(next<2)expanded=false;
        if(next is 1 or 2 && libraryBrowser){libraryBrowser=false;vm.Reset();}
        pane=next;
        singleDetail=singleNav=false;
        Layout();
        if(next<2)RefreshInspector();
        if(next==4)RenderJobs();
        if(next==6)BatchHint();
        if(!Animate || !IsLoaded)return;
        if(visible && Reading.IsVisible && ready && (old!=next || next==2))
        {
            Dispatcher.InvokeAsync(()=>{
                if(!Reading.IsVisible || Reader.CoreWebView2==null)return;
                int dx=(int)Math.Round(center-LeftWidth.ActualWidth-MiddleWidth.ActualWidth/2);
                if(Math.Abs(dx)>2)Run(()=>Reader.CoreWebView2.ExecuteScriptAsync($"window.slidePage?.({dx})"));
            },System.Windows.Threading.DispatcherPriority.Loaded);
        }
        if(next==old)return;
        if(next==0)Fade(LibraryPanel,180);
        if(next<2){Fade(Navigation);Fade(Inspector,180,8);}
        else if(next==2)Fade(BrowserPane,220);
        else if(next==3)Fade(EditorPane,150,12);
        else Fade(ToolContent);
    }
    private void Layout()
    {
        if(StatusScope==null)return;
        double w=ActualWidth>0?ActualWidth:Width;
        bool compact=w<960,libraryWeb=LibraryBrowserVisible,side=pane is 2 or 3 || libraryWeb,tools=pane>=4;
        bool left=pane<2 && (!libraryWeb || !compact) && (dragActive!=null || (compact?singleNav:w>=1280?!outlineHidden:singleNav));
        bool standaloneEdit=pane==3 && editParent is 0 or 5 or 6;
        bool middle=!tools && (libraryWeb?w>=780:side?vm.Current!=null && !expanded && !compact && !standaloneEdit:!compact || !(singleNav || singleDetail));
        bool detail=pane<2 && !libraryWeb && !resumeBrowser && (compact?singleDetail:!inspectorHidden);
        RightToggle.Visibility=Show(pane<=2);
        RightToggle.ToolTip=libraryWeb?"关闭浏览器，恢复文献详情":resumeBrowser?"恢复浏览器侧栏":detail || BrowserContext?"隐藏右侧栏":"显示右侧栏";
        RightToggle.RenderTransformOrigin=new Point(.5,.5);
        RightToggle.RenderTransform=new ScaleTransform(detail || BrowserContext?1:-1,1);
        bool right=side || detail;
        Brand.Visibility=Show(w>=1110);
        Mode.Visibility=Show(w>=710);
        StatusScope.Visibility=Show(w>=600);
        LibraryTab.Visibility=Show(w>=570 || pane==0 || pane==1);
        PdfTabsScroll.Visibility=Show(readingTabs.Count>0);
        OtherTab.Content=pane switch {2=>"浏览器",3=>EditorTitle.Text,4=>"任务中心",5=>"设置",6=>"导入文献",_=>""};
        OtherTab.Visibility=Show((side && !libraryWeb || tools) && w>=680);
        ReturnButton.Visibility=Show(!libraryWeb && (vm.Origin?.Original!=null || side) && !tools && !standaloneEdit);
        BrowseButton.Visibility=Show(!InTrash && (!side || libraryWeb) && !tools && w>=600);
        PptButton.Content=w<650?"PPT":"PPT 演示";
        JobsButton.Visibility=Show(w>=730 && pane!=4);
        CompactJobsButton.Visibility=Show(w<730 && pane!=4);
        Highlight(LibraryTab,pane==0,true);Highlight(OtherTab,true,true);
        HighlightReadingTabs();
        Navigation.Visibility=Show(left);
        LibraryNav.Visibility=Show(pane==0);
        Outline.Visibility=Show(pane==1);
        LibraryPanel.Visibility=Show(middle && pane==0);
        Reading.Visibility=Show(middle && pane!=0);
        Inspector.Visibility=Show(detail);
        Side.Visibility=Show(side);
        BrowserPane.Visibility=Show(BrowserContext);
        BrowserClose.ToolTip=libraryWeb?"关闭浏览器，恢复文献详情":"返回论文";
        Expand.Visibility=Show(!libraryWeb);
        InspectorTabs.Visibility=Show(pane==1);
        EditorPane.Visibility=Show(pane==3);
        EditorPane.MaxWidth=middle?double.PositiveInfinity:790;
        ToolsPane.Visibility=Show(tools);
        TaskPane.Visibility=Show(pane==4);
        SettingsPane.Visibility=Show(pane==5);
        ImportPane.Visibility=Show(pane==6);
        ToolTitle.Text=pane switch{4=>"任务中心",5=>"设置与备份",6=>"导入预览",_=>""};
        ToolHint.Text=pane switch{4=>"查看接收进度、确认归属或重试失败任务",5=>"外观、浏览入口与本地资料库",6=>"选择 PDF、BibTeX 或 RIS 文件，核对后再写入资料库",_=>""};
        LeftSplit.Visibility=Show(left && middle);
        RightSplit.Visibility=Show(middle && right);
        // A WebView2 uses a child HWND. Keep the splitter outside its client rectangle.
        Reading.Margin=LibraryPanel.Margin=new Thickness(0,0,middle && right?RightSplit.Width:0,0);
        ToolContent.Margin=w<730?new Thickness(8):new Thickness(36,22,36,22);
        double available=Math.Max(0,w-24);
        double reserved=libraryWeb?720:right?752:460;
        LeftWidth.MinWidth=left && middle?220:0;
        LeftWidth.MaxWidth=left && middle?Math.Clamp(available-reserved,220,420):double.PositiveInfinity;
        LeftWidth.Width=left?(middle?new(Math.Min(sidebar,LeftWidth.MaxWidth)):new(1,GridUnitType.Star)):new(0);
        double afterLeft=available-(left && middle?LeftWidth.Width.Value:0);
        MiddleWidth.MinWidth=middle && right?(libraryWeb?360:Math.Clamp(afterLeft-292,360,460)):0;
        MiddleWidth.Width=middle || tools?new(1,GridUnitType.Star):new(0);
        RightWidth.MinWidth=middle && right?(libraryWeb?360:side?430:292):0;
        RightWidth.MaxWidth=middle && libraryWeb?Math.Max(360,afterLeft-360):middle && !side?Math.Max(292,Math.Min(720,afterLeft-MiddleWidth.MinWidth)):double.PositiveInfinity;
        RightWidth.Width=right?(middle?new(libraryWeb?Math.Clamp(w*webFraction,360,RightWidth.MaxWidth):side?Math.Clamp(w*webFraction,430,w-480):Math.Min(detailWidth,RightWidth.MaxWidth)):new(1,GridUnitType.Star)):new(0);
        CompactDetails.Visibility=Show(!libraryWeb && (!Inspector.IsVisible || compact));
        UpdateSearchContext();
        if(pane==6)BatchHint();
        Expand.Content=expanded?"收起":"展开";
    }
}
