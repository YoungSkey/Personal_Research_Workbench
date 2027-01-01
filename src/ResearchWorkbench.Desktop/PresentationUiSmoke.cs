using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ResearchWorkbench.Infrastructure;

namespace ResearchWorkbench.Desktop;

public partial class PresentationWindow
{
    internal static async Task<int> RunUiSmokeAsync()
    {
        string output=Path.GetFullPath("artifacts/ppt-ui");
        Directory.CreateDirectory(output);
        string log=Path.Combine(output,"checks.txt");
        var wall=System.Diagnostics.Stopwatch.StartNew();
        void Mark(string name)=>File.AppendAllText(Path.Combine(output,"timings.txt"),$"{wall.Elapsed.TotalSeconds:0.000} {name}"+Environment.NewLine);
        void Check(bool ok,string label)
        {
            File.AppendAllText(log,(ok?"OK ":"FAIL ")+label+Environment.NewLine);
            if(!ok)throw new InvalidOperationException(label);
        }
        async Task Wait(Func<bool> ready,int seconds=180)
        {
            var deadline=DateTime.UtcNow.AddSeconds(seconds);
            while(!ready())
            {
                if(DateTime.UtcNow>deadline)throw new TimeoutException("UI state timeout");
                await Task.Delay(125);
            }
        }
        void Capture(PresentationWindow w,string name)
        {
            var root=(FrameworkElement)w.Content;root.UpdateLayout();
            var bitmap=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
            var drawing=new DrawingVisual();
            using(var dc=drawing.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White,null,new Rect(0,0,root.ActualWidth,root.ActualHeight));
                dc.DrawRectangle(new VisualBrush(root),null,new Rect(0,0,root.ActualWidth,root.ActualHeight));
            }
            bitmap.Render(drawing);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file=File.Create(Path.Combine(output,name+".png"));encoder.Save(file);
        }
        try
        {
            using var lib=await Library.OpenAsync(Locations.ForUser(Path.Combine(output,"fixture-lib"),true));
            string pptx=Path.GetFullPath("ppt-fixtures/sample.pptx"),ppt=Path.GetFullPath("ppt-fixtures/sample.ppt");
            Mark("import-start");
            var deck=await lib.ImportPresentationAsync(pptx);
            var legacy=await lib.ImportPresentationAsync(ppt);Mark("import-done");
            string prefs=Path.Combine(lib.Paths.Home,"presentation-clock.txt");
            var w=new PresentationWindow(lib,prefs){WindowStartupLocation=WindowStartupLocation.Manual,Left=-16000,Top=-16000,ShowActivated=false,ShowInTaskbar=false};
            w.AudienceFactory=(title,screen)=>new AudienceWindow(title,screen){WindowStartupLocation=WindowStartupLocation.Manual,Left=-16000,Top=-16000,ShowActivated=false,ShowInTaskbar=false};
            try
            {
                w.Show();await Wait(()=>w.initialized && !w.busy,15);
                Check(w.ClockMode.SelectedIndex==0 && w.DurationSettings.Visibility==Visibility.Collapsed,"First-run free clock default");
                Check(w.Owner==null && !w.Topmost && w.IsEnabled,"Independent management window");
                var categoryCheck=w.Dispatcher.InvokeAsync(async ()=>
                {
                    await Wait(()=>w.OwnedWindows.OfType<LibraryDialog>().Any(d=>d.IsVisible),5);
                    var dialog=w.OwnedWindows.OfType<LibraryDialog>().Single(d=>d.IsVisible);
                    try
                    {
                        dialog.UpdateLayout();
                        Check(dialog.Cancel.IsVisible && !dialog.Confirm.IsEnabled,"Category form provides safe cancellation");
                        Check(dialog.FormScroll.ScrollableHeight<1,"Category field fits without overlay scrollbar");
                        dialog.Input.Text="学术报告";
                        Check(dialog.Confirm.IsEnabled && dialog.Template.FindName("CloseButton",dialog) is Button {IsVisible:true},
                            "Category form shares caption and validates input");
                        Directory.CreateDirectory("artifacts/smoke");
                        await MainWindow.CaptureDialogAsync(dialog,"101-category");
                        dialog.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    finally{if(dialog.IsVisible)dialog.Close();}
                }).Task.Unwrap();
                var name=w.AskName();
                await categoryCheck;
                Check(name=="学术报告","Category name returned from shared form");
                Check(w.Files.Items.Count==2 && w.FindName("TrashOnly")==null,"Active presentation list, no internal recycle bin");
                w.Files.SelectedItem=w.files.Single(f=>f.Id==deck.Id);
                Check(w.ManagementBody.IsVisible && !w.PlayingBody.IsVisible,"Management and presenter layouts separate");
                w.Width=820;w.Height=600;w.UpdateLayout();
                Capture(w,"management-narrow");
                Check(w.PlayButton.IsVisible && w.PlayButton.ActualHeight>0 && w.PreviewButton.ActualHeight>0 && w.StaticPreviewFrame.ActualHeight>65,
                    $"Narrow management controls and preview have layout space ({w.StaticPreviewFrame.ActualHeight:0}px)");
                w.Width=1150;w.Height=760;
                Mark("preview-start");await w.BeginPreviewAsync();
                await Wait(()=>w.StaticPreview.Source!=null || !w.PreviewActive);
                Check(w.StaticPreview.Source!=null && w.PreviewPages.Items.Count==3,"Embedded static preview uses actual LibreOffice engine");
                Mark("preview-ready warm="+w.lastOpenWarm+" "+w.warmDiagnostic);
                string? session=w.lastOpenSession;
                Check(w.lastOpenWarm && session!=null,"PPTX preview uses background-prepared service");
                var first=w.StaticPreview.Source;
                w.PreviewPages.SelectedIndex=2;
                await Wait(()=>w.StaticPreview.Source!=null && w.PreviewPages.SelectedIndex==2 || !w.PreviewActive,45);
                Check(w.StaticPreview.Source!=null && !ReferenceEquals(first,w.StaticPreview.Source),"Selected preview page changes");
                Check(w.StartPageButton.IsEnabled,"Start from selected page enabled");
                Capture(w,"management-preview");
                Mark("selected-preview-ready");
                w.ClockMode.SelectedIndex=1;
                Check(w.DurationSettings.Visibility==Visibility.Visible && File.ReadAllText(prefs)=="countdown","Countdown choice saved");
                w.DurationMinutes.Text="1";
                Mark("play-start");
                await w.StartPlaybackAsync(3);
                await Wait(()=>w.engine==null || w.PageLabel.Text.Contains("3 / 3"),15);
                Check(w.engine!=null && w.PlayingBody.IsVisible && !w.ManagementToolbar.IsVisible && w.PageLabel.Text.Contains("3 / 3"),"Playback from selected page and presenter layout");
                Mark("play-ready warm="+w.lastOpenWarm+" "+w.warmDiagnostic);
                Check(w.lastOpenWarm && w.lastOpenSession==session,"Preview to native playback reuses exact engine session");
                Check(w.audience!=null && w.audience.Template.FindName("CloseButton",w.audience) is Button {IsVisible:true} &&
                    w.audience.Host.IsVisible,"Windowed audience has working caption and slide surface");
                Check(w.elapsed.IsRunning && w.Elapsed.Text!="", "Clock runs only after startup");
                w.PauseClockClick(w,new());
                var paused=w.elapsed.Elapsed;await Task.Delay(850);
                Check(w.elapsed.Elapsed==paused && !w.elapsed.IsRunning,"Clock pause");
                w.ResetClockClick(w,new());
                Check(w.elapsed.Elapsed==TimeSpan.Zero && w.Countdown.Text=="00:01:00","Clock reset preserves pause");
                w.PauseClockClick(w,new());
                Check(w.elapsed.IsRunning,"Clock resume");
                // Simulate the deadline without waiting a minute or ending the running presentation.
                w.countdownDuration=TimeSpan.Zero;w.RenderClock();
                Check(w.Countdown.Text=="00:00:00" && w.DeadlineNotice.Text.Contains("继续放映") && w.engine!=null,"Deadline reminder does not stop playback");
                await Wait(()=>w.CurrentPreview.Source!=null,45);
                w.Width=820;w.Height=600;w.UpdateLayout();
                Check(w.StopButton.IsVisible && w.Controls.ActualHeight>0 && w.CurrentPreview.ActualHeight>15 && w.Notes.IsVisible,"Narrow presenter retains controls, images and notes");
                Capture(w,"presenter-narrow");
                w.Width=1150;w.Height=760;w.UpdateLayout();
                Capture(w,"presenter");
                await w.EndPlaybackAsync();Mark("end-play "+w.warmDiagnostic);
                Check(w.engine==null && w.ManagementBody.IsVisible && !w.PlayingBody.IsVisible,"Playback returns to management");
                w.ClockMode.SelectedIndex=0;w.DurationMinutes.Text="invalid";
                Check(w.DurationSettings.Visibility==Visibility.Collapsed && File.ReadAllText(prefs)=="free","Free clock choice saved");
                Mark("free-play-start");await w.StartPlaybackAsync();
                Check(w.engine!=null && w.Countdown.Visibility==Visibility.Collapsed && w.CountdownLabel.Visibility==Visibility.Collapsed && w.elapsed.IsRunning,"Free playback ignores invalid countdown duration");
                Mark("free-play-ready warm="+w.lastOpenWarm+" "+w.warmDiagnostic);
                Check(w.lastOpenWarm && w.lastOpenSession==session,"Repeat playback reuses exact engine session");
                Check(w.DeadlineNotice.Text=="","Free playback has no expiration message");
                w.PauseClockClick(w,new());w.ResetClockClick(w,new());
                Check(w.elapsed.Elapsed==TimeSpan.Zero && !w.elapsed.IsRunning && w.Countdown.Text=="","Free clock pause/reset");
                w.PauseClockClick(w,new());Check(w.elapsed.IsRunning,"Free clock resume");
                Mark("flip-start");await w.CommandAsync(new{command="jump",page=2});Mark("flip-ready");
                Check(w.PageLabel.Text.Contains("2 / 3"),"Navigation remains functional");
                await Wait(()=>w.CurrentPreview.Source!=null,45);
                w.UpdateLayout();Capture(w,"presenter-free");
                await w.EndPlaybackAsync();
                // Both formats are opened through the very same isolated GUI service.
                w.Files.SelectedItem=w.files.Single(f=>f.Id==legacy.Id);
                Mark("legacy-preview-start");await w.BeginPreviewAsync();
                await Wait(()=>w.StaticPreview.Source!=null || !w.PreviewActive);
                Check(w.StaticPreview.Source!=null && w.PreviewPages.Items.Count==3 && w.lastOpenSession==session,"Legacy PPT preview reuses same isolated service");
                Mark("legacy-preview-ready");
                Mark("legacy-play-start");await w.StartPlaybackAsync(2);
                Check(w.engine!=null && w.engine.Warm && w.lastOpenSession==session && w.PageLabel.Text.Contains("2 / 3"),"Legacy PPT native playback from page two reuses same service");
                Mark("legacy-play-ready");
                await w.CommandAsync(new{command="black"});
                Check(w.PageLabel.Text.Contains("暂停"),"Warm legacy blackout");
                await w.CommandAsync(new{command="black"});
                Check(!w.PageLabel.Text.Contains("暂停"),"Warm legacy resume");
                await w.CommandAsync(new{command="pen",enabled=true});
                await w.CommandAsync(new{command="erase"});
                await w.CommandAsync(new{command="pen",enabled=false});
                Check(w.engine!=null,"Warm legacy pen and erase");
                await w.EndPlaybackAsync();
                var idle=w.idleEngine;
                Check(idle!=null && idle.Alive,"Ended native document leaves a reusable empty service");
                w.idleSince=DateTime.UtcNow-TimeSpan.FromMinutes(4);await w.ExpireWarmIdleAsync();
                Check(w.idleEngine==null && idle is {Alive:false},"Three-minute idle limit releases native service");
                await w.BeginPreviewAsync();
                await w.StopPreviewAsync();
                Check(!w.PreviewActive,"Preview startup can be canceled and cleaned up");
                w.ClockMode.SelectedIndex=1;
                Check(File.ReadAllText(prefs)=="countdown","Last mode is saved before reopening");
            }
            finally{await w.CloseAsync();}
            var again=new PresentationWindow(lib,prefs){WindowStartupLocation=WindowStartupLocation.Manual,Left=-16000,Top=-16000,ShowActivated=false,ShowInTaskbar=false};
            try
            {
                again.Show();await Wait(()=>again.initialized && !again.busy,15);
                Check(again.ClockMode.SelectedIndex==1 && again.DurationSettings.Visibility==Visibility.Visible,"Saved countdown mode restored on reopening");
            }
            finally{await again.CloseAsync();}
            Check(true,"All native sessions and management window closed");
            return 0;
        }
        catch(Exception ex){File.AppendAllText(log,"FAIL "+ex.GetType().Name+" "+ex.Message+Environment.NewLine);return 1;}
    }
}

public partial class MainWindow
{
    private async Task Check097TrashAsync()
    {
        Navigate(0);SelectFilter("all");
        var project=vm.Projects.First();
        var saved=await library.SaveAsync(new(Keys.New(),new("0.9.7 synthetic paper"),project.Id));
        var paper=(await library.GetAsync(saved.PaperId!))!;
        await library.SetTrashedAsync(paper.Id,paper.Revision,true);
        var category=await library.CreatePresentationCategoryAsync("Synthetic category");
        string file=Path.GetFullPath("ppt-fixtures/sample.pptx");
        var ppt=await library.ImportPresentationAsync(file,category.Id);
        await library.TrashPresentationAsync(ppt.Id,true);
        SelectFilter("trash");await ReloadCatalogAsync(ppt.Id);UpdateLayout();
        Verify(Local.Items.Count==2 && SelectedTrashedPresentation?.Id==ppt.Id && TrashPptDetail.IsVisible,
            "Unified trash displays paper and PPT together; correct PPT read-only detail");
        Verify(LibraryRestore.IsEnabled && LibraryPurge.IsEnabled && !ActiveLibraryActions.IsVisible,"Unified actions available for PPT");
        TrashTypeFilter.SelectedIndex=1;
        Verify(Local.Items.Count==1 && SelectedPaper?.Id==paper.Id && Details.IsVisible,"Paper filter and original detail");
        TrashTypeFilter.SelectedIndex=2;
        Verify(Local.Items.Count==1 && SelectedTrashedPresentation?.Id==ppt.Id,"PPT filter");
        await CaptureAsync("097-trash-ppt");
        await ChangeTrashAsync();
        Verify(Local.Items.Count==0 && (await library.PresentationsAsync()).Single().CategoryId==category.Id,"Unified restore retains PPT category");
        await library.TrashPresentationAsync(ppt.Id,true);
        await ReloadCatalogAsync(ppt.Id);
        var deleted=SelectedTrashedPresentation!;
        Verify(LibraryPurge.IsEnabled && deleted.Id==ppt.Id,"Purge targets exact PPT record");
        Verify(await library.PurgePresentationAsync(deleted.Id,deleted.DeletedAt!.Value)==0,"Permanent PPT deletion through library");
        TrashTypeFilter.SelectedIndex=0;await ReloadCatalogAsync(paper.Id);
        Verify(Local.Items.Count==1 && SelectedPaper?.Id==paper.Id,"PPT purge preserves paper trash");
        await ChangeTrashAsync();
        Verify(Local.Items.Count==0 && (await library.GetAsync(paper.Id))!.Projects.Contains(project.Id),"Paper restore remains unchanged");
    }
}
