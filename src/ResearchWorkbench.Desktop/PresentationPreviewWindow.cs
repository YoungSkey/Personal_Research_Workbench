using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ResearchWorkbench.Desktop;

internal sealed class PresentationPreviewWindow : Window
{
    private readonly ListBox thumbnails=new(){Width=184,HorizontalContentAlignment=HorizontalAlignment.Stretch};
    private readonly Image image=new(){Stretch=Stretch.Uniform};
    private readonly TextBlock notes=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(8)};
    private readonly TextBlock status=new(){Margin=new Thickness(8)};
    private readonly Button play=new(){Content="从当前页放映",IsEnabled=false,Margin=new Thickness(4)};
    private readonly Button more=new(){Content="生成更多缩略图",IsEnabled=false,Margin=new Thickness(4)};
    private readonly Dictionary<int,(ListBoxItem Item,Image Thumbnail)> items=[];
    private readonly Dictionary<int,(ImageSource? Image,string Notes)> cache=[];
    private PresentationEngine? engine;
    private readonly CancellationTokenSource startup=new();
    private int count;
    private bool busy,closed,closing;
    internal int StartPage {get;private set;}
    internal PresentationPreviewWindow(string title,string path)
    {
        WindowFrame.Attach(this,"Presentation",true);
        play.Tag="Presentation";
        play.Style=(Style)System.Windows.Application.Current.FindResource("PptPrimaryButton");
        more.Tag="Add";
        more.Style=(Style)System.Windows.Application.Current.FindResource("PptButton");
        Title=title+" · 静态预览";Width=970;Height=690;MinWidth=620;MinHeight=480;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var layout=new DockPanel{Margin=new Thickness(16),Background=(Brush)System.Windows.Application.Current.FindResource("Canvas")};
        var bottom=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,8,0,0)};
        bottom.Children.Add(play);bottom.Children.Add(more);bottom.Children.Add(status);
        DockPanel.SetDock(bottom,Dock.Bottom);layout.Children.Add(bottom);
        DockPanel.SetDock(thumbnails,Dock.Left);layout.Children.Add(thumbnails);
        var right=new DockPanel{Margin=new Thickness(12,0,0,0)};
        var remarks=new ScrollViewer{Content=notes,MaxHeight=125,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        DockPanel.SetDock(remarks,Dock.Bottom);right.Children.Add(remarks);
        right.Children.Add(new Border
        {
            Background=(Brush)System.Windows.Application.Current.FindResource("Canvas"),
            BorderBrush=(Brush)System.Windows.Application.Current.FindResource("Line"),
            BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(16),
            Padding=new Thickness(12),
            Child=image
        });
        layout.Children.Add(right);Content=layout;
        play.Click+=async (_,_)=>{if(thumbnails.SelectedItem is ListBoxItem {Tag:int page}){StartPage=page;await FinishAsync();}};
        more.Click+=async (_,_)=>await PopulateAsync();
        thumbnails.SelectionChanged+=async (_,_)=>await ShowSelectedAsync();
        Closing+=OnClosing;
        Loaded+=async (_,_)=>await OpenAsync(path);
    }
    private async Task OpenAsync(string path)
    {
        busy=true;status.Text="正在加载静态预览…";
        try
        {
            var started=await PresentationEngine.StartAsync(path,IntPtr.Zero,1,1,startup.Token);
            engine=started.Engine;count=started.State.GetProperty("count").GetInt32();
            for(int i=1;i<=count;i++)
            {
                var panel=new StackPanel{Margin=new Thickness(2)};
                panel.Children.Add(new TextBlock{Text=$"第 {i} 页"});
                var thumb=new Image{Height=70,Stretch=Stretch.Uniform};
                panel.Children.Add(thumb);
                var item=new ListBoxItem{Content=panel,Tag=i};
                items.Add(i,(item,thumb));thumbnails.Items.Add(item);
            }
            thumbnails.SelectedIndex=0;
            status.Text=$"共 {count} 页 · 静态预览";
        }
        catch(Exception){status.Text="无法打开预览，请核对文稿格式或本地引擎。";}
        finally{busy=false;more.IsEnabled=engine!=null;play.IsEnabled=engine!=null;}
        if(engine!=null){await ShowSelectedAsync();await PopulateAsync();}
    }
    private async Task<(ImageSource? Image,string Notes)> GetAsync(int page)
    {
        if(cache.TryGetValue(page,out var existing))return existing;
        var state=await engine!.SendAsync(new{command="preview",page});
        var source=PresentationWindow.LoadImage(engine.PreviewPath(state));
        string text=state.TryGetProperty("notes",out var n)?n.GetString()??"":"";
        var result=(source,text);
        cache[page]=result;
        items[page].Thumbnail.Source=source;
        return result;
    }
    private async Task ShowSelectedAsync()
    {
        if(busy || closing || engine==null || thumbnails.SelectedItem is not ListBoxItem {Tag:int page})return;
        busy=true;
        try
        {
            var data=await GetAsync(page);
            image.Source=data.Image;notes.Text=string.IsNullOrWhiteSpace(data.Notes)?"（本页无备注或无法读取）":data.Notes;
            status.Text=$"第 {page} / {count} 页 · 静态预览";
        }
        catch(Exception){status.Text="此页预览无法生成；可尝试直接放映。";}
        finally{busy=false;}
        if(thumbnails.SelectedItem is ListBoxItem {Tag:int current} && current!=page)await ShowSelectedAsync();
    }
    private async Task PopulateAsync()
    {
        if(busy || closing || engine==null)return;
        busy=true;more.IsEnabled=false;
        try
        {
            foreach(int page in Enumerable.Range(1,count).Where(i=>!cache.ContainsKey(i)).Take(8))
            {
                if(closing)break;
                await GetAsync(page);
            }
        }
        catch(Exception){status.Text="部分静态缩略图无法生成。";}
        finally{busy=false;more.IsEnabled=cache.Count<count;}
        await ShowSelectedAsync();
    }
    private async void OnClosing(object? sender,CancelEventArgs e)
    {
        if(closed)return;
        e.Cancel=true;
        await Task.Yield();
        await FinishAsync();
    }
    private async Task FinishAsync()
    {
        if(closing)return;
        closing=true;
        startup.Cancel();
        while(busy)await Task.Delay(60);
        if(engine!=null)await engine.DisposeAsync();
        startup.Dispose();
        closed=true;Close();
    }
}
