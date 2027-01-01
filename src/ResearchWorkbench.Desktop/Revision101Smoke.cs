using System.Windows.Controls;
using System.Windows.Input;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    // Run with --sample --smoke --no-webview --check-101 in a fresh working directory.
    private async Task Check101Async()
    {
        Verify(library.Paths.Sample && catalog.Length==0,"Disposable library starts with zero papers");
        Navigate(0);
        SelectFilter("all");
        int baseline=Projects.Items.Count;
        ProjectLine RowFor(string id)=>Projects.Items.Cast<ProjectLine>().Single(p=>p.Project.Id==id);

        async Task<ProjectRef> SaveProject(string name,ProjectRef? current=null,ProjectRef? parent=null,bool capture=false)
        {
            async Task Fill()
            {
                await UntilAsync(()=>OwnedWindows.OfType<LibraryDialog>().Any(d=>d.IsVisible));
                var d=OwnedWindows.OfType<LibraryDialog>().Single(w=>w.IsVisible);
                try
                {
                    d.Input.Text=name;
                    d.ProjectDescription.Text="课题资料与文献整理";
                    if(parent==null)d.Choice.SelectedIndex=0;
                    else d.Choice.SelectedItem=parent.Path;
                    Verify(d.Choice.SelectedIndex>=0 && (parent==null || Equals(d.Choice.SelectedItem,parent.Path)),
                        "Project dialog selects intended parent");
                    ((Button)d.ColorPalette.Children[2]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Verify(d.ProjectColor.Text=="#16866B" && d.Confirm.IsEnabled,"Preset swatch and valid form");
                    if(capture)
                    {
                        d.UpdateLayout();
                        Verify(d.ColorPalette.Children.Count==6 && d.FormScroll.ScrollableHeight<1,"All project fields fit at default size");
                        await CaptureDialogAsync(d,"101-project");
                        d.Choice.IsDropDownOpen=true;
                        await Task.Delay(260);
                        var popup=(System.Windows.Controls.Primitives.Popup)d.Choice.Template.FindName("PART_Popup",d.Choice);
                        var first=(ComboBoxItem)d.Choice.ItemContainerGenerator.ContainerFromIndex(0);
                        Verify(first.IsSelected && first.Template.FindName("Tick",first) is FrameworkElement {IsVisible:true},
                            "Dropdown selected row uses a checkmark");
                        CaptureElement((FrameworkElement)popup.Child,"101-dropdown");
                        d.Choice.IsDropDownOpen=false;
                        d.ProjectColor.Text="#zzzzzz";
                        Verify(!d.Confirm.IsEnabled,"Invalid custom color cannot be saved");
                        d.ProjectColor.Text="#567A9F";
                        d.Height=380;
                        d.UpdateLayout();
                        Verify(d.FormScroll.ScrollableHeight>0 && d.Confirm.IsVisible,"Compact height preserves scrollable fields and fixed actions");
                    }
                    d.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally{if(d.IsVisible)d.Close();}
            }
            var fill=Dispatcher.InvokeAsync(Fill).Task.Unwrap();
            await ProjectDialogAsync(current);
            await fill;
            var project=(await library.ProjectsAsync()).Single(p=>p.Name==name);
            var row=RowFor(project.Id);
            Verify(row.Count==0 && row.Project==project && ReferenceEquals(Projects.SelectedItem,row) &&
                row.Project.ParentId==parent?.Id && LibraryTitle.Text==name,
                "Saved project is selected and matches database: "+name);
            return project;
        }

        var a=await SaveProject("视觉生成研究",capture:true);
        Verify(Projects.Items.Count==baseline+1 && a.Color=="#567A9F","New root appears immediately with custom color");
        var b=await SaveProject("实验记录",parent:a);
        Verify(Projects.Items.Count==baseline+2 && RowFor(b.Id).Project.ParentId==a.Id,"Child appears under parent");
        a=await SaveProject("视觉生成与评测",a);
        Verify(RowFor(b.Id).Project.Path==a.Name+" / "+b.Name,"Rename refreshes descendant path");
        b=await SaveProject("独立实验记录",b);
        Verify(RowFor(b.Id).Project.ParentId==null,"Move child to top level without papers");
        b=await SaveProject("实验记录",b,a);
        Verify(RowFor(b.Id).Project.Path==a.Name+" / "+b.Name,"Moving back updates parent and child path");
        await CaptureAsync("101-empty-projects");
        var remove=Dispatcher.InvokeAsync(()=>
        {
            var d=OwnedWindows.OfType<LibraryDialog>().Single(w=>w.IsVisible);
            d.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        await DeleteProjectAsync(a);
        await remove;
        Verify(Projects.Items.Count==baseline+1 && RowFor(b.Id).Project.ParentId==null &&
            !vm.Projects.Any(p=>p.Id==a.Id) && catalog.Length==0,"Deleting parent refreshes rows and promotes child");

        await ShowLocalSearchAsync();
        var search=localSearch!;
        await UntilAsync(()=>search.StateTitle.Text=="文献库中暂无文献");
        search.SetTerm("示例检索词");
        await UntilAsync(()=>search.StateTitle.Text=="未找到匹配文献");
        Verify(search.EmptyState.IsVisible && search.CopyTerm.IsEnabled,"Search distinguishes empty library from no matches");
        await CaptureDialogAsync(search,"101-search");
        search.Width=search.MinWidth;
        search.Height=search.MinHeight;
        App.ApplyAppearance(1);
        await CaptureDialogAsync(search,"101-search-compact");
        var close=(Button)search.Template.FindName("CloseButton",search);
        Verify(close.IsEnabled && close.IsVisible,"Search close command is available");
        ((RoutedCommand)close.Command).Execute(null,close);
        await UntilAsync(()=>localSearch==null);
        var attachment=new AttachmentDialog(this,catalog,null,null,null,"确认归属","请选择要补充全文的文献。");
        attachment.Show();
        await CaptureDialogAsync(attachment,"101-attachment");
        attachment.Close();
        App.ApplyAppearance(0);

        async Task CheckNotice(NoticeKind kind,bool accept)
        {
            async Task Respond()
            {
                await UntilAsync(()=>OwnedWindows.OfType<Notice>().Any(n=>n.IsVisible));
                var dialog=OwnedWindows.OfType<Notice>().Single(n=>n.IsVisible);
                try
                {
                    Verify(!dialog.Proceed.IsDefault && dialog.Cancel.IsCancel && dialog.Cancel.IsVisible,
                        "Explicit confirmation with safe cancellation: "+kind);
                    await CaptureDialogAsync(dialog,"101-notice-"+kind);
                    if(accept)dialog.Proceed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    else dialog.Close();
                }
                finally{if(dialog.IsVisible)dialog.Close();}
            }
            var reply=Dispatcher.InvokeAsync(Respond).Task.Unwrap();
            bool result=kind==NoticeKind.Warning
                ?Notice.Ask(this,"退出后将清除该入口下所有网站的浏览数据与登录会话。已保存的收藏会保留。","确认退出站点？","退出站点",kind)
                :Notice.Ask(this,"此操作不可撤销，库外原件不受影响。","最终确认","永久删除",kind);
            await reply;
            Verify(result==accept,"Dialog result matches explicit user action: "+kind);
        }
        await CheckNotice(NoticeKind.Warning,false);
        await CheckNotice(NoticeKind.Destructive,true);
        var inform=Dispatcher.InvokeAsync(()=>
        {
            var dialog=System.Windows.Application.Current.Windows.OfType<Notice>().Single(w=>w.IsVisible);
            try
            {
                Verify(dialog.Cancel.Visibility==Visibility.Collapsed && dialog.Proceed.IsDefault,
                    "Startup information can be acknowledged without an owner window");
                dialog.Proceed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally{if(dialog.IsVisible)dialog.Close();}
        });
        Notice.Inform(null,"资料库仍保留在原位置。","个人科研工作台");
        await inform;
        SelectFilter("trash");
        await ReloadCatalogAsync();
        Verify(TrashTypeFilter.Style==FindResource("Dropdown") && !LibraryPurge.IsEnabled,"Trash reuses rounded filter and disables empty actions");
        await CaptureAsync("101-trash");
    }
}
