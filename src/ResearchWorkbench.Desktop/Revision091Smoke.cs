using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private async Task Check091Async()
    {
        await FlushNotesAsync();
        Navigate(0);
        Width=1440;Height=810;
        SelectFilter("all");
        await UntilAsync(()=>Local.IsVisible && Navigation.IsVisible);
        Verify(Projects.SelectedItem==null && LocalSearchButton.IsVisible && LibraryOrganize.IsVisible &&
            LibraryExport.IsVisible && LibraryTrash.IsVisible,"Library direct actions and single global search");
        var parent=vm.Projects.First(p=>p.ParentId==null);
        foreach(var theme in new[]{0,1,0})
        {
            App.ApplyAppearance(theme);
            var menu=Menu(FilterButton,[("组合筛选",()=>{}),("重置筛选",()=>{})]);
            await UntilAsync(()=>menu.IsVisible && menu.ActualWidth>50);
            Verify(menu.Items.Cast<MenuItem>().All(item=>Visuals<ContentPresenter>(item).Any(p=>p.ActualWidth>30 &&
                p.ActualHeight>10 && p.TranslatePoint(new Point(),item).X>=0 &&
                p.TranslatePoint(new Point(),item).X+p.ActualWidth<=item.ActualWidth+1)),"Menu header visible after theme switch "+theme);
            menu.IsOpen=false;
            await CaptureAsync("direct-tools-theme-"+theme);
        }
        async Task FillProject(string title,string name,string description,string color,bool create)
        {
            await UntilAsync(()=>OwnedWindows.OfType<LibraryDialog>().Any(w=>w.Title==title));
            var d=OwnedWindows.OfType<LibraryDialog>().Single(w=>w.Title==title);
            d.Input.Text=name;
            d.ProjectDescription.Text=description;
            d.ProjectColor.Text=color;
            if(create)d.Choice.SelectedIndex=Array.FindIndex(vm.Projects,p=>p.Id==parent.Id)+1;
            Verify(d.Confirm.IsEnabled && d.ProjectAppearanceArea.IsVisible,"Project name, parent, description and color are editable");
            await CaptureDialogAsync(d,create?"project-create":"project-edit");
            d.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        var creation=Dispatcher.InvokeAsync(()=>FillProject("新建课题","0.9.1 课题","界面验证简介","#16866B",true)).Task.Unwrap();
        NewProjectClick(this,new());
        await creation;
        await UntilAsync(()=>vm.Projects.Any(p=>p.Name=="0.9.1 课题"));
        var created=vm.Projects.Single(p=>p.Name=="0.9.1 课题");
        Verify(created.ParentId==parent.Id && created.Description=="界面验证简介" && created.Color=="#16866B","Created child and metadata persisted");
        SelectFilter("all");
        UpdateLayout();
        var row=Projects.Items.Cast<ProjectLine>().Single(p=>p.Project.Id==created.Id);
        Projects.ScrollIntoView(row);UpdateLayout();
        var container=(ListBoxItem)Projects.ItemContainerGenerator.ContainerFromItem(row);
        var rowMenu=ShowProjectMenu(container,row,PlacementMode.Bottom);
        var edit=rowMenu.Items.OfType<MenuItem>().Single(b=>Equals(b.Tag,"修改课题"));
        var remove=rowMenu.Items.OfType<MenuItem>().Single(b=>Equals(b.Tag,"删除课题"));
        await UntilAsync(()=>edit.IsVisible && remove.IsVisible);
        Verify(Projects.SelectedItem==null,"Row menu can edit and delete the target without selecting a topic");
        rowMenu.IsOpen=false;
        var editing=Dispatcher.InvokeAsync(()=>FillProject("修改课题","0.9.1 修改","已修改简介","#CB5361",false)).Task.Unwrap();
        edit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await editing;
        await UntilAsync(()=>vm.Projects.Any(p=>p.Id==created.Id && p.Name=="0.9.1 修改"));
        var changed=vm.Projects.Single(p=>p.Id==created.Id);
        Verify(changed.Description=="已修改简介" && changed.Color=="#CB5361","Edited exact topic without relying on current selection");
        SelectFilter("all");UpdateLayout();
        var count=catalog.Length;
        foreach(bool confirm in new[]{false,true})
        {
            var actual=Projects.Items.Cast<ProjectLine>().Single(p=>p.Project.Id==created.Id);
            Projects.ScrollIntoView(actual);UpdateLayout();
            var item=(ListBoxItem)Projects.ItemContainerGenerator.ContainerFromItem(actual);
            var actions=ShowProjectMenu(item,actual,PlacementMode.Bottom);
            var button=actions.Items.OfType<MenuItem>().Single(b=>Equals(b.Tag,"删除课题"));
            actions.IsOpen=false;
            var answer=Dispatcher.InvokeAsync(async ()=>{
                await UntilAsync(()=>OwnedWindows.OfType<LibraryDialog>().Any(w=>w.Title=="删除课题"));
                var d=OwnedWindows.OfType<LibraryDialog>().Single(w=>w.Title=="删除课题");
                if(confirm)d.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));else d.Close();
            }).Task.Unwrap();
            button.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await answer;
            if(confirm)await UntilAsync(()=>vm.Projects.All(p=>p.Id!=created.Id));
            Verify((await library.ProjectsAsync()).Any(p=>p.Id==created.Id)!=confirm && catalog.Length==count,
                confirm?"Confirmed exact topic deletion preserves papers":"Cancel preserves exact topic");
        }
        lastLookupTerm=A;
        var search=Dispatcher.InvokeAsync(async ()=>{
            await UntilAsync(()=>localSearch!=null);
            var dlg=localSearch!;
            await UntilAsync(()=>dlg.SearchResults.Items.Count>0);
            Verify(dlg.SearchResults.Items.Cast<PaperView>().Any(p=>p.Title==A) && dlg.FilterHere.IsVisible,
                "Global local search results and current-list filter");
            await CaptureDialogAsync(dlg,"091-search");
            dlg.FilterHere.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }).Task.Unwrap();
        await ShowLocalSearchAsync();await search;
        await UntilAsync(()=>LibraryQuery==A && Local.Items.Count==1);
        Verify(Local.Items.Cast<PaperLine>().Single().Paper.Title==A,"Current-list filtering remains reachable");
        Verify(localSearch?.IsVisible==true,"Filter leaves modeless search open");
        CloseLocalSearch();
        LibraryQuery="";
        await CaptureAsync("091-library");
    }
}
