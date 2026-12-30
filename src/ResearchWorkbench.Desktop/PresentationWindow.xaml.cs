using Microsoft.Win32;
using ResearchWorkbench.Application;
using ResearchWorkbench.Domain;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ResearchWorkbench.Desktop;

public partial class PresentationWindow : Window
{
    private readonly IPresentationLibrary library;
    private PresentationCategoryRef[] categories=[];
    private PresentationFileView[] files=[];
    private PresentationEngine? engine;
    private CancellationTokenSource? startupCancellation;
    private AudienceWindow? audience;
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(450)};
    private readonly Stopwatch elapsed=new();
    private readonly PresentationCategoryRef all=new("","全部分类"), none=new("","未分类");
    private bool initialized,busy,closing,closed,commandBusy,ending;
    private Task? closeTask;
    private bool refreshPending;
    private readonly string? clockPreferences;
    private bool countdownEnabled;
    private bool preferencesLoaded;
    private TimeSpan countdownDuration=TimeSpan.FromMinutes(20);
    internal event Action? LibraryChanged;
    internal Func<string,PresentationDisplays.Display?,AudienceWindow>? AudienceFactory;
    private int currentPage,slideCount;
    private string? playingId;
    private (int Width,int Height) size;

    public PresentationWindow(IPresentationLibrary library,string? clockPreferences=null)
    {
        this.library=library;this.clockPreferences=clockPreferences;
        InitializeComponent();
        WindowCorners.Attach(this);
        Loaded+=async (_,_)=>await WorkAsync(async ()=>
        {
            DisplayBox.ItemsSource=PresentationDisplays.List();
            DisplayBox.SelectedIndex=0;
            DualMode.IsEnabled=DisplayBox.Items.Count>1;
            EngineHint.Text=PresentationEngine.Available
                ?"动画、切换和内嵌媒体按 LibreOffice 兼容能力播放；预览为静态画面。"
                :"未找到随包播放引擎。仍可管理 PPT；安装包中的 PresentationEngine 目录必须与程序同级。";
            initialized=true;
            LoadClockPreference();
            await ReloadAsync();
            BeginWarmup();
        });
        Closing+=OnClosing;
        timer.Tick+=async (_,_)=>await PollAsync();
    }
    private PresentationFileView? Selected=>Files.SelectedItem as PresentationFileView;
    private static string? Category(ComboBox box)=>(box.SelectedItem as PresentationCategoryRef)?.Id is {Length:>0} id?id:null;
    private async Task WorkAsync(Func<Task> work)
    {
        if(busy || closing)return;
        busy=true;UpdateButtons();
        try{await work();}
        catch(WorkbenchException ex){Status.Text=ex.Code switch
        {
            Failure.UnsupportedFormat=>"无法识别此文件。仅支持普通 PPT / PPTX。",
            Failure.TooLarge=>"文件大小超出本版支持范围（512 MiB）。",
            Failure.IntegrityFailed=>"文件校验未通过，请从原文件或备份恢复。",
            Failure.FileMissing=>"文件已不存在。",
            Failure.PolicyDenied=>"演示文稿含外部链接或媒体引用。本版仅允许本地嵌入内容。",
            _=>"操作未完成："+ex.Code
        };}
        catch(OperationCanceledException){Status.Text="已取消启动放映，原始文件未修改。";}
        catch(Exception)
        {Status.Text="操作未完成。请检查文件、存储空间或播放引擎后重试。";}
        finally
        {
            busy=false;UpdateButtons();
            if(refreshPending && !closing && engine==null && audience==null)
            {refreshPending=false;await RefreshLibraryAsync();}
        }
    }
    private async Task ReloadAsync(string? selected=null)
    {
        selected??=Selected?.Id;
        var filter=Category(CategoryFilter);
        categories=await library.PresentationCategoriesAsync();
        CategoryFilter.ItemsSource=new[]{all}.Concat(categories);
        CategoryFilter.SelectedItem=categories.FirstOrDefault(c=>c.Id==filter)??all;
        CategoryBox.ItemsSource=new[]{none}.Concat(categories);
        files=await library.PresentationsAsync();
        ApplyFilter(selected);
    }
    private void ApplyFilter(string? selected=null)
    {
        if(!initialized)return;
        selected??=Selected?.Id;
        var term=SearchBox.Text.Trim();
        var category=Category(CategoryFilter);
        var visible=files.Where(p=>(category==null || p.CategoryId==category) &&
            (RecentOnly.IsChecked!=true || p.LastPlayedAt!=null) &&
            (term.Length==0 || p.Title.Contains(term,StringComparison.CurrentCultureIgnoreCase) ||
             p.OriginalName.Contains(term,StringComparison.CurrentCultureIgnoreCase))).ToArray();
        Files.ItemsSource=visible;
        Files.SelectedItem=visible.FirstOrDefault(p=>p.Id==selected)??visible.FirstOrDefault();
        UpdateButtons();
    }
    private void FilterChanged(object sender,RoutedEventArgs e)=>ApplyFilter();
    private void SearchChanged(object sender,TextChangedEventArgs e)=>ApplyFilter();
    internal Task RefreshLibraryAsync()
    {
        if(!initialized || closing)return Task.CompletedTask;
        if(busy || engine!=null || audience!=null || ending){refreshPending=true;return Task.CompletedTask;}
        return WorkAsync(()=>ReloadAsync());
    }
    private void MainWindowClick(object sender,RoutedEventArgs e)
    {
        if(System.Windows.Application.Current?.MainWindow is MainWindow main)
        {
            if(main.WindowState==WindowState.Minimized)main.WindowState=WindowState.Normal;
            main.Activate();
        }
    }
    private void MinimizeClick(object sender,RoutedEventArgs e)=>SystemCommands.MinimizeWindow(this);
    private void MaximizeClick(object sender,RoutedEventArgs e)
    {
        if(WindowState==WindowState.Maximized)SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }
    private void CloseClick(object sender,RoutedEventArgs e)=>Close();
    private void WindowStateChanged(object? sender,EventArgs e)
    {
        bool maximized=WindowState==WindowState.Maximized;
        PresentationMaximize.Content=maximized?"Restore":"Maximize";
        WindowCorners.SetRounded(this,!maximized);
    }
    private void FileChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!initialized)return;
        var item=Selected;
        ResetPreviewFor(item?.Id);
        SelectedTitle.Text=item?.Title??"请导入或选择演示资料";
        SelectedInfo.Text=item==null?"":$"{item.Format.ToUpperInvariant()} · {item.Bytes/1024d/1024:0.0} MiB · "+
            (item.Slides>0?$"{item.Slides} 页 · ":"")+item.LastPlayed;
        TitleBox.Text=item?.Title??"";
        CategoryBox.SelectedItem=categories.FirstOrDefault(c=>c.Id==item?.CategoryId)??none;
        SelectedTitle.ToolTip=item?.Title;
        UpdateButtons();
    }
    private void UpdateButtons()
    {
        if(!initialized)return;
        bool selected=Selected is {Trashed:false}, can=!busy && !ending && engine==null && audience==null && !closing;
        bool presenting=engine!=null || audience!=null || ending || startupCancellation!=null;
        ManagementToolbar.Visibility=ManagementBody.Visibility=presenting?Visibility.Collapsed:Visibility.Visible;
        PlayingBody.Visibility=presenting?Visibility.Visible:Visibility.Collapsed;
        ManagementToolbar.IsEnabled=can;
        Files.IsEnabled=can;
        DisplaySettings.IsEnabled=can;
        PlayButton.IsEnabled=can && selected && PresentationEngine.Available;
        PreviewButton.IsEnabled=can && selected && PresentationEngine.Available && !PreviewActive;
        CancelPreviewButton.IsEnabled=can && PreviewActive;
        MorePreviewButton.IsEnabled=can && PreviewActive && previewPages.Length>0 && previewPages.Any(p=>!p.Attempted);
        StartPageButton.IsEnabled=can && selected && PreviewPages.SelectedItem is InlinePreviewPage && PresentationEngine.Available;
        SaveButton.IsEnabled=can && selected;
        Metadata.IsEnabled=can && selected;
        TrashButton.IsEnabled=can && selected;
        StopButton.IsEnabled=engine!=null || startupCancellation!=null;
        PauseClockButton.IsEnabled=ResetClockButton.IsEnabled=engine!=null && !ending;
        Controls.IsEnabled=engine!=null;
    }
    private async void ImportClick(object sender,RoutedEventArgs e)
    {
        if(engine!=null || audience!=null){Status.Text="请先结束放映。";return;}
        var dialog=new OpenFileDialog{Filter="PowerPoint 演示文稿|*.ppt;*.pptx",Multiselect=true};
        if(dialog.ShowDialog(this)!=true)return;
        await WorkAsync(async ()=>
        {
            var accepted=0;var failed=0;string? last=null;var reasons=new HashSet<string>();
            int number=0;
            foreach(var path in dialog.FileNames)
            {
                Status.Text=$"正在导入 {++number} / {dialog.FileNames.Length} 份 PPT…";
                try
                {
                    var item=await library.ImportPresentationAsync(path,Category(CategoryFilter));
                    last=item.Id;accepted++;
                }
                catch(WorkbenchException ex){failed++;reasons.Add(ex.Code==Failure.PolicyDenied?"含外部引用":ex.Code==Failure.TooLarge?"超出 512 MiB":ex.Code==Failure.UnsupportedFormat?"文件格式不受支持":"资料导入失败");}
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){failed++;reasons.Add("文件无法读取或写入");}
            }
            await ReloadAsync(last);LibraryChanged?.Invoke();
            Status.Text=$"成功处理 {accepted} 个文件，失败 {failed} 个。相同内容复用已有资料，原件未修改。"+(reasons.Count>0?" 失败原因："+string.Join("、",reasons):"");
        });
    }
    private async void CategoryClick(object sender,RoutedEventArgs e)
    {
        if(engine!=null || audience!=null)return;
        var name=AskName();
        if(name==null)return;
        await WorkAsync(async ()=>{await library.CreatePresentationCategoryAsync(name);await ReloadAsync();});
    }
    private string? AskName()
    {
        var dialog=new Window{Title="新建 PPT 分类",Owner=this,Width=390,Height=170,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        WindowCorners.Attach(dialog);
        var panel=new StackPanel{Margin=new Thickness(18)};
        panel.Children.Add(new TextBlock{Text="分类名称"});
        var input=new TextBox{Margin=new Thickness(0,8,0,8),MaxLength=120};
        panel.Children.Add(input);
        var ok=new Button{Content="创建",IsDefault=true,HorizontalAlignment=HorizontalAlignment.Right};
        ok.Click+=(_,_)=>{if(!string.IsNullOrWhiteSpace(input.Text))dialog.DialogResult=true;};
        panel.Children.Add(ok);dialog.Content=panel;
        dialog.Loaded+=(_,_)=>input.Focus();
        return dialog.ShowDialog()==true?input.Text:null;
    }
    private async void SaveClick(object sender,RoutedEventArgs e)
    {
        if(Selected is not {} item)return;
        await WorkAsync(async ()=>{await library.EditPresentationAsync(item.Id,TitleBox.Text,Category(CategoryBox));await ReloadAsync(item.Id);Status.Text="资料信息已保存，不修改 PPT 内容。";});
    }
    private async void TrashClick(object sender,RoutedEventArgs e)
    {
        if(Selected is not {} item)return;
        if(!item.Trashed && MessageBox.Show(this,"将此演示资料移入回收站？原始文件不受影响。","PPT 演示",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        await WorkAsync(async ()=>
        {
            await StopPreviewAsync();
            await library.TrashPresentationAsync(item.Id,true);
            await ReloadAsync();LibraryChanged?.Invoke();
            Status.Text="已移入主工作台回收站，可在那里恢复或永久删除。";
        });
    }
    private async void FileDoubleClick(object sender,MouseButtonEventArgs e)=>await StartPlaybackAsync();
    private async void PlayClick(object sender,RoutedEventArgs e)=>await StartPlaybackAsync();
    private async void StartPageClick(object sender,RoutedEventArgs e)
    {
        if(PreviewPages.SelectedItem is InlinePreviewPage page)await StartPlaybackAsync(page.Number);
    }
    private Task StartPlaybackAsync(int startPage=1)=>WorkAsync(async ()=>
    {
        if(Selected is not {Trashed:false} item || audience!=null || !PresentationEngine.Available)return;
        if(DualMode.IsChecked==true && PresentationDisplays.List().Length<2){Status.Text="双屏模式需要连接第二台显示器。";return;}
        countdownEnabled=ClockMode.SelectedIndex==1;
        if(countdownEnabled)
        {
            if(!int.TryParse(DurationMinutes.Text,out int minutes) || minutes is <1 or >1440)
            {Status.Text="请输入 1–1440 分钟的倒计时时长。";DurationMinutes.Focus();return;}
            countdownDuration=TimeSpan.FromMinutes(minutes);
        }
        elapsed.Reset();RenderClock();
        PageLabel.Text="正在启动放映…";
        CurrentPreview.Source=NextPreview.Source=null;
        Notes.Text="正在启动放映…";
        Status.Text="正在核对资料与启动本地放映引擎…";
        using var startup=new CancellationTokenSource();
        startupCancellation=startup;
        UpdateButtons();
        try
        {
            await StopPreviewAsync();
            startup.Token.ThrowIfCancellationRequested();
            var screen=DisplayBox.SelectedItem as PresentationDisplays.Display;
            // Independent audience window as well: it can be shown on its chosen
            // display without pinning the presenter window underneath it.
            var window=AudienceFactory?.Invoke(item.Title,screen)??new AudienceWindow(item.Title,screen);
            audience=window;
            window.EndRequested+=async ()=>{if(engine!=null)await EndPlaybackAsync();else startupCancellation?.Cancel();};
            window.CommandRequested+=async request=>await CommandAsync(request);
            window.Show();
            if(DualMode.IsChecked==true && screen!=null)window.FullScreen(screen);
            await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Loaded);
            size=window.Host.Pixels();
            var opened=await OpenDocumentAsync(item,window.Host.HostHandle,size.Width,size.Height,startPage,startup.Token);
            engine=opened.Engine;
            playingId=item.Id;playingFile=item;
            slideCount=opened.State.GetProperty("count").GetInt32();
            JsonElement initial=opened.State;
            elapsed.Restart();RenderClock();currentPage=0;timer.Start();
            await library.RememberPresentationAsync(item.Id,slideCount);
            UpdateButtons();
            Status.Text="正在放映。关闭观众窗口或点击结束放映可返回资料管理。";
            await UpdateStateAsync(initial);
            if(DualMode.IsChecked==true)Activate();
        }
        catch{await EndPlaybackAsync();throw;}
        finally{startupCancellation=null;UpdateButtons();}
    });
    private void LoadClockPreference()
    {
        try
        {
            if(clockPreferences!=null && File.Exists(clockPreferences))
                ClockMode.SelectedIndex=File.ReadAllText(clockPreferences).Trim()=="countdown"?1:0;
        }
        catch(IOException){}
        catch(UnauthorizedAccessException){}
        preferencesLoaded=true;
        DurationSettings.Visibility=ClockMode.SelectedIndex==1?Visibility.Visible:Visibility.Collapsed;
    }
    private void ClockModeChanged(object sender,SelectionChangedEventArgs e)
    {
        if(DurationSettings==null || ClockMode==null)return;
        DurationSettings.Visibility=ClockMode.SelectedIndex==1?Visibility.Visible:Visibility.Collapsed;
        if(!preferencesLoaded || clockPreferences==null)return;
        try
        {
            string temp=clockPreferences+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.WriteAllText(temp,ClockMode.SelectedIndex==1?"countdown":"free");
                File.Move(temp,clockPreferences,true);
            }
            finally{if(File.Exists(temp))File.Delete(temp);}
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {Status.Text="计时模式已应用，但未能保存为下次默认设置。";}
    }
    internal static string ClockText(TimeSpan span)
    {
        span=span<TimeSpan.Zero?TimeSpan.Zero:span;
        return $"{(long)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";
    }
    private void RenderClock()
    {
        TimeSpan remaining=countdownDuration-elapsed.Elapsed;
        Elapsed.Text=ClockText(elapsed.Elapsed);
        Countdown.Visibility=CountdownLabel.Visibility=countdownEnabled?Visibility.Visible:Visibility.Collapsed;
        Countdown.Text=countdownEnabled?ClockText(TimeSpan.FromSeconds(Math.Ceiling(Math.Max(0,remaining.TotalSeconds)))):"";
        bool expired=countdownEnabled && remaining<=TimeSpan.Zero;
        DeadlineNotice.Text=expired?"已到预定时间（继续放映）":engine!=null && !elapsed.IsRunning?"计时已暂停":"";
        if(expired)Countdown.SetResourceReference(TextBlock.ForegroundProperty,"Danger");else Countdown.ClearValue(TextBlock.ForegroundProperty);
        PauseClockButton.Content=elapsed.IsRunning?"暂停计时":"继续计时";
    }
    private void PauseClockClick(object sender,RoutedEventArgs e)
    {
        if(engine==null)return;
        if(elapsed.IsRunning)elapsed.Stop();else elapsed.Start();
        RenderClock();
    }
    private void ResetClockClick(object sender,RoutedEventArgs e)
    {
        if(engine==null)return;
        bool running=elapsed.IsRunning;
        elapsed.Reset();if(running)elapsed.Start();
        RenderClock();
    }
    private async Task PollAsync()
    {
        RenderClock();
        if(engine==null || commandBusy || busy || ending)return;
        if(audience!=null && audience.Host.Pixels()!=size)
        {
            size=audience.Host.Pixels();
            await CommandAsync(new{command="resize",width=size.Width,height=size.Height},true);
        }
        else await CommandAsync(new{command="state"},true);
    }
    private readonly SemaphoreSlim controlGate=new(1,1);
    private async Task CommandAsync(object request,bool poll=false)
    {
        var active=engine;
        if(active==null || ending)return;
        if(poll){if(!controlGate.Wait(0))return;}else await controlGate.WaitAsync();
        commandBusy=true;
        try
        {
            if(active!=engine || ending)return;
            await UpdateStateAsync(await active.SendAsync(request));
        }
        catch(Exception ex) when(ex is IOException or InvalidOperationException or JsonException or TimeoutException)
        {
            if(active==engine){Status.Text="放映引擎已停止或通信失败，原始资料未修改。";await EndPlaybackAsync();}
        }
        finally{commandBusy=false;controlGate.Release();}
    }
    private async Task UpdateStateAsync(JsonElement state)
    {
        if(!state.GetProperty("running").GetBoolean()){await EndPlaybackAsync();return;}
        int page=state.GetProperty("page").GetInt32();
        bool black=state.GetProperty("paused").GetBoolean();
        PageLabel.Text=$"第 {page} / {slideCount} 页"+(black?" · 暂停":"");
        audience?.SetStatus(PageLabel.Text);
        if(page==currentPage || engine==null || playingFile==null)return;
        currentPage=page;
        if(page<1 || page>slideCount)return;
        DisplayPlaybackCache(playingFile,page);
        RequestPlaybackImages();
    }
    internal static BitmapImage? LoadImage(string? path)
    {
        if(path==null)return null;
        try
        {
            var image=new BitmapImage();
            image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.UriSource=new Uri(path);image.EndInit();image.Freeze();
            return image;
        }
        catch(Exception ex) when(ex is IOException or NotSupportedException or FileFormatException){return null;}
    }
    private async void PreviousClick(object s,RoutedEventArgs e)=>await CommandAsync(new{command="previous"});
    private async void NextClick(object s,RoutedEventArgs e)=>await CommandAsync(new{command="next"});
    private async void JumpClick(object s,RoutedEventArgs e)
    {
        if(int.TryParse(JumpPage.Text,out int page) && page>=1 && page<=slideCount)await CommandAsync(new{command="jump",page});
        else Status.Text="请输入有效页码。";
    }
    private async void BlackClick(object s,RoutedEventArgs e)=>await CommandAsync(new{command="black"});
    private async void PenChanged(object s,RoutedEventArgs e)=>await CommandAsync(new{command="pen",enabled=PenMode.IsChecked==true});
    private async void EraseClick(object s,RoutedEventArgs e)=>await CommandAsync(new{command="erase"});
    private void LaserChanged(object s,RoutedEventArgs e)=>audience?.SetLaser(LaserMode.IsChecked==true);
    private async void StopClick(object s,RoutedEventArgs e)
    {
        if(engine==null && startupCancellation!=null){startupCancellation.Cancel();return;}
        await EndPlaybackAsync();
    }
    private async Task EndPlaybackAsync()
    {
        if(ending)return;
        ending=true;
        try
        {
            timer.Stop();elapsed.Stop();RenderClock();
            var active=engine;engine=null;
            var window=audience;audience=null;
            if(playbackPreviewTask is {} render)await render;
            if(active!=null)await ReleaseDocumentAsync(active);
            playingFile=null;
            window?.Finish();
            currentPage=0;slideCount=0;PageLabel.Text="未放映";
            PenMode.IsChecked=false;LaserMode.IsChecked=false;
            if(playingId!=null && !closing)
            {
                var id=playingId;playingId=null;
                refreshPending=false;await ReloadAsync(id);
                Status.Text="放映结束，演示资料与原始文件未修改。";
            }
        }
        catch(Exception){Status.Text="已结束放映；资料列表刷新失败，请重新打开演示窗口。";}
        finally{ending=false;UpdateButtons();}
    }
    private async void OnClosing(object? sender,CancelEventArgs e)
    {
        if(closed)return;
        e.Cancel=true;
        // WPF forbids a second Close while its Closing event is still executing.
        await Task.Yield();
        await CloseAsync();
    }
    internal Task CloseAsync()=>closeTask??=CloseCoreAsync();
    private async Task CloseCoreAsync()
    {
        if(closed)return;
        closing=true;
        startupCancellation?.Cancel();
        await StopPreviewAsync();
        while(busy || commandBusy || ending)await Task.Delay(100);
        await EndPlaybackAsync();
        await CloseWarmupAsync();
        closed=true;Close();
    }
}

internal sealed class AudienceWindow : Window
{
    internal PresentationHost Host {get;}=new();
    private readonly DockPanel layout=new();
    private readonly WrapPanel toolbar=new(){Orientation=Orientation.Horizontal,Margin=new Thickness(6)};
    private readonly TextBlock position=new(){Margin=new Thickness(7,0,7,0)};
    private bool finishing,full;
    private Rect original;
    private readonly PresentationDisplays.Display? preferred;
    private PresentationLaser? laser;
    internal event Func<Task>? EndRequested;
    internal event Func<object,Task>? CommandRequested;
    internal AudienceWindow(string title,PresentationDisplays.Display? preferred)
    {
        this.preferred=preferred;
        WindowCorners.Attach(this);
        Title=title+" · 放映";Width=1000;Height=650;MinWidth=500;MinHeight=350;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;Background=Brushes.Black;
        var bar=new Border{Child=toolbar};
        bar.SetResourceReference(Border.BackgroundProperty,"Surface");
        DockPanel.SetDock(bar,Dock.Bottom);layout.Children.Add(bar);
        toolbar.Children.Add(position);
        Add("上一效果",()=>CommandRequested?.Invoke(new{command="previous"})??Task.CompletedTask);
        Add("下一效果",()=>CommandRequested?.Invoke(new{command="next"})??Task.CompletedTask);
        Add("黑屏 / 恢复",()=>CommandRequested?.Invoke(new{command="black"})??Task.CompletedTask);
        Add("激光笔",()=>{SetLaser(laser==null);return Task.CompletedTask;});
        Add("全屏 (F11)",()=>{ToggleFullScreen();return Task.CompletedTask;});
        Add("结束 (Esc)",()=>EndRequested?.Invoke()??Task.CompletedTask);
        layout.Children.Add(Host);Content=layout;
        PreviewKeyDown+=async (_,e)=>
        {
            if(e.Key==Key.F11){ToggleFullScreen();e.Handled=true;}
            if(e.Key==Key.Escape){e.Handled=true;if(EndRequested!=null)await EndRequested();}
            if(e.Key is Key.Right or Key.PageDown or Key.Space){e.Handled=true;if(CommandRequested!=null)await CommandRequested(new{command="next"});}
            if(e.Key is Key.Left or Key.PageUp){e.Handled=true;if(CommandRequested!=null)await CommandRequested(new{command="previous"});}
        };
        Closing+=async (_,e)=>{if(!finishing){e.Cancel=true;await Task.Yield();if(EndRequested!=null)await EndRequested();}};
    }
    private void Add(string text,Func<Task> action)
    {
        string? tag=text switch
        {
            "上一效果"=>"Previous",
            "下一效果"=>"Next",
            "黑屏 / 恢复"=>"Black",
            "激光笔"=>"Presentation",
            "全屏 (F11)"=>"Expand",
            "结束 (Esc)"=>"Stop",
            _=>null
        };
        var button=new Button{Content=text,Tag=tag,Style=(Style)System.Windows.Application.Current.FindResource("PptButton"),Margin=new Thickness(3,0,3,0)};
        button.Click+=async (_,_)=>await action();toolbar.Children.Add(button);
    }
    internal void SetStatus(string status)=>position.Text=status;
    private void ToggleFullScreen()
    {
        if(full)
        {
            full=false;WindowStyle=WindowStyle.SingleBorderWindow;ResizeMode=ResizeMode.CanResize;WindowCorners.SetRounded(this,true);
            Left=original.Left;Top=original.Top;Width=original.Width;Height=original.Height;toolbar.Visibility=Visibility.Visible;
        }
        else
        {
            var screens=PresentationDisplays.List();
            if(screens.Length>0)FullScreen(preferred??screens.FirstOrDefault(s=>s.Primary)??screens[0]);
        }
    }
    internal void FullScreen(PresentationDisplays.Display screen)
    {
        if(full)return;
        original=new Rect(Left,Top,ActualWidth,ActualHeight);
        full=true;WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;toolbar.Visibility=Visibility.Collapsed;
        WindowCorners.SetRounded(this,false);
        PresentationDisplays.Place(new WindowInteropHelper(this).Handle,screen);
    }
    internal void SetLaser(bool enabled)
    {
        if(enabled && laser==null)laser=new PresentationLaser(this,Host);
        else if(!enabled && laser!=null){laser.Dispose();laser=null;}
    }
    internal void Finish(){finishing=true;SetLaser(false);Close();}
}

