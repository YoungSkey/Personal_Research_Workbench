using System.Windows.Controls;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private static readonly string[] Colors=["Gold","Mint","Blue","Rose"];
    private static readonly string[] ColorNames=["金黄","薄荷绿","天蓝","玫瑰红"];
    private int markRequest,pendingAnnotations;
    private string? shownMarks;
    private async Task LoadMarksAsync(string id,string? focus=null)
    {
        int seq=++markRequest;
        var marks=await library.AnnotationsAsync(id);
        if(seq!=markRequest)return;
        if(vm.Current?.Id==id && reader.Active==vm.Current.AttachmentId)reader.Paint(marks,focus);
        if(Inspected?.Id!=id)return;
        shownMarks=id;
        MarkList.ItemsSource=marks;
        MarkPanel.Header=$"摘录与批注  ·  {marks.Length}";
        MarkPanel.Visibility=Show(marks.Length>0);
    }
    private void UpdateMarkPanel(PaperView? p)
    {
        if(shownMarks==p?.Id && p?.Deleted==null)return;
        MarkPanel.Visibility=Visibility.Collapsed;
        shownMarks=null;
        if(p!=null && p.Deleted==null && notes && p.AttachmentCount>0)
            Run(()=>LoadMarksAsync(p.Id));
    }
    private void RotatePage(object s,RoutedEventArgs e)
    {
        if(pane!=1 || vm.Current==null){vm.Message="请先打开需要旋转的 PDF。";return;}
        var pos=reader.Position;
        Run(()=>OpenAsync(vm.Current,pos with {Rotation=(pos.Rotation+90)%360,X=0,Y=0}));
    }
    private void ToggleContinuous(object sender,RoutedEventArgs args)=>Run(ToggleContinuousAsync);
    private async Task ToggleContinuousAsync()
    {
        if(opening || vm.Current==null || pane!=1)return;
        reader.Continuous=!reader.Continuous;
        try {await reader.MoveAsync(reader.Position);}
        catch {reader.Continuous=!reader.Continuous;throw;}
        Highlight(ContinuousTool,reader.Continuous);
        SavePreferences();
        UpdateReaderTools();
        await LoadMarksAsync(vm.Current.Id);
        Reader.Focus();
        vm.Message=reader.Continuous?"连续阅读 · 可滚动跨页或输入页码。":"单页阅读";
    }
    private string activeTool="";
    private void ToolState(string tool)
    {
        activeTool=tool;
        Highlight(PenTool,tool=="pen");
        Highlight(EraserTool,tool=="eraser");
        Highlight(BookmarkTool,tool=="bookmark");
        Highlight(AreaTool,tool=="area");
        if(tool!="")vm.Message=tool switch
        {
            "pen"=>"画笔 · 拖动绘制，松开保存。按 Esc 退出。",
            "eraser"=>"橡皮 · 点击或划过笔迹，松开擦除整笔。按 Esc 退出。",
            "bookmark"=>"书签 · 点击页面中的位置，填写书签内容。按 Esc 退出。",
            _=>"拖动框选批注区域，按 Esc 取消。"
        };
        else if(!opening)vm.Message="正在阅读本地 PDF";
    }
    private void ActivateTool(string tool)
    {
        if(reader.HasEditor){vm.Message="请先保存或取消当前批注。仍可继续阅读。";return;}
        if(opening || pane is not (1 or 2) || vm.Current==null || reader.Active=="")
        {vm.Message="请先打开 PDF。";return;}
        if(!Reading.IsVisible){singleDetail=singleNav=false;Layout();}
        Reader.Focus();
        reader.Tool(tool);
    }
    private void PenClick(object sender,RoutedEventArgs args)=>ActivateTool("pen");
    private void EraserClick(object sender,RoutedEventArgs args)=>ActivateTool("eraser");
    private void BookmarkClick(object sender,RoutedEventArgs args)=>ActivateTool("bookmark");
    private void AreaClick(object s,RoutedEventArgs e)=>ActivateTool("area");

    private void ShowEditingMark()
    {
        if(vm.Current!=null && reader.HasEditor)Navigate(1);
        vm.Message="请先保存或取消正在编辑的批注，再切换或关闭此 PDF。";
    }
    private async Task SaveEditorAsync(MarkInput input,Annotation? mark,Action<bool,string?> reply)
    {
        bool saved=false;
        string? message=null;
        pendingAnnotations++;
        try
        {
            if(mark==null)await library.AddAnnotationAsync(input);
            else await library.ChangeAnnotationAsync(mark,input.Comment,input.Color);
            saved=true;
        }
        catch(Exception ex)
        {
            var code=ex is WorkbenchException w?w.Code:Failure.WriteFailed;
            audit.Record(EventName.Error,code);
            message=vm.Message=WorkspaceModel.Explain(code);
        }
        finally{pendingAnnotations--;reply(saved,message);}
        if(!saved)return;
        await LoadMarksAsync(input.PaperId);
        vm.Message=$"已保存至原 PDF 版本第 {input.Location.Page} 页。";
    }

    private async Task EraseStrokesAsync(Annotation[] hits)
    {
        if(opening || vm.Current?.AttachmentId!=reader.Active || hits.Length==0)return;
        var plain=hits.Where(m=>m.Links==0 && m.Comment=="" && m.Quote=="").ToArray();
        if(plain.Length>0)
        {
            pendingAnnotations++;
            try {await library.EraseInkAsync(plain);}
            finally {pendingAnnotations--;}
            if(reader.Active!=plain[0].AttachmentId)return;
            await LoadMarksAsync(plain[0].PaperId);
        }
        vm.Message=plain.Length==hits.Length?$"已擦除 {plain.Length} 笔，已返回普通阅读":
            $"已擦除 {plain.Length} 笔。带评论或笔记引用的笔迹已保留，请到批注列表确认删除。";
    }
    private LibraryDialog MarkDialog(string title,string quote,string comment,string color)
    {
        var dialog=new LibraryDialog(this,title,quote==""?"框选区域可直接保存，也可以写下评论。":quote);
        dialog.Choose("颜色",ColorNames,Math.Max(0,Array.IndexOf(Colors,color)));
        dialog.TextInputField("评论",comment);
        dialog.Input.MaxLength=4000;
        dialog.Input.AcceptsReturn=true;
        dialog.Input.Height=115;
        dialog.Input.TextWrapping=TextWrapping.Wrap;
        dialog.Input.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        dialog.Input.VerticalContentAlignment=VerticalAlignment.Top;
        return dialog;
    }
    private async Task SaveMarkAsync(string action,string quote,PageGeometry shape)
    {
        if(opening || pane is not (1 or 2) || vm.Current is not {} p || reader.Active!=p.AttachmentId)return;
        var input=new MarkInput(Keys.New(),p.Id,reader.Active,reader.Position,shape,action is "area" or "ink"?"Area":"Text",quote,Color:action=="ink"?"Blue":"Gold");
        pendingAnnotations++;
        try {await library.AddAnnotationAsync(input);}
        finally {pendingAnnotations--;}
        if(vm.Current?.AttachmentId!=input.AttachmentId)return;
        await LoadMarksAsync(p.Id);
        if(action=="ink"){vm.Message="笔迹已保存，已返回普通阅读";return;}
        if(action=="note")
        {
            if(vm.Origin?.Original?.Id==p.Id)vm.Reset();
            excerpt=null;
            ShowNotes(this,new());
            MarkPanel.IsExpanded=true;
            var mark=(await library.AnnotationsAsync(p.Id)).Single(x=>x.Id==input.Id);
            await LinkMarkAsync(mark);
        }
        vm.Message="已保存到当前 PDF 版本。点击批注页码可回到原文。";
    }
    private void JumpMark(object sender,RoutedEventArgs e)
    {
        if(sender is Button {DataContext:Annotation mark})Run(()=>JumpMarkAsync(mark));
    }
    private async Task JumpMarkAsync(Annotation mark)
    {
        var p=await library.GetAsync(mark.PaperId)??throw new WorkbenchException(Failure.TargetChanged);
        var version=(await library.VersionsAsync(p.Id)).SingleOrDefault(x=>x.Id==mark.AttachmentId);
        if(version?.Available!=true){vm.Message="批注所在的 PDF 已缺失。请在管理版本中重新定位原文件。";return;}
        await OpenVersionAsync(p,version,new(mark.PageNo,mark.Scale,Rotation:mark.Rotation));
        if(reader.Active==mark.AttachmentId && reader.Position.Page==mark.PageNo)
        {
            await LoadMarksAsync(p.Id,mark.Id);
            vm.Message=$"已定位至原版本第 {mark.PageNo} 页。";
        }
    }
    private void ManageMark(object sender,RoutedEventArgs e)
    {
        if(sender is not Button {DataContext:Annotation mark})return;
        Menu(sender,[
            (mark.IsBookmark?"编辑书签与颜色":"编辑评论与颜色",()=>Run(()=>EditMarkAsync(mark))),
            (mark.Links==0?"摘录至笔记":"解除笔记引用",()=>Run(()=>LinkMarkAsync(mark))),
            ("删除批注…",()=>Run(()=>EditMarkAsync(mark,true)))]);
    }
    private async Task EditMarkAsync(Annotation mark,bool remove=false)
    {
        string? comment=null;
        string color=mark.Color;
        if(remove)
        {
            if(MessageBox.Show(this,$"删除第 {mark.PageNo} 页批注？将解除 {mark.Links} 条笔记引用，已写入笔记的文字会保留。",
                "删除批注",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
        }
        else
        {
            if(pane is 1 or 2 && vm.Current!=null)
            {
                if(reader.HasEditor){ShowEditingMark();return;}
                if(reader.Active!=mark.AttachmentId)await JumpMarkAsync(mark);
                if(!reader.ShowExistingEditor(mark)){vm.Message="无法打开此批注，请核对原 PDF 版本后重试。";return;}
                if(!Reading.IsVisible)Navigate(1);
                Reader.Focus();return;
            }
            var dialog=MarkDialog(mark.IsBookmark?"编辑书签":"编辑批注",mark.IsBookmark && mark.Quote==""?"请输入书签内容":mark.Quote,mark.Comment,color);
            if(dialog.ShowDialog()!=true)return;
            comment=dialog.Input.Text;
            if(mark.IsBookmark && string.IsNullOrWhiteSpace(comment)){vm.Message="书签内容不能为空，原书签已保留。";return;}
            color=Colors[dialog.Choice.SelectedIndex];
        }
        await library.ChangeAnnotationAsync(mark,comment,color);
        await ReloadCatalogAsync(mark.PaperId);
        await LoadMarksAsync(mark.PaperId);
    }
    private async Task LinkMarkAsync(Annotation mark)
    {
        await FlushNotesAsync();
        if(mark.Links>0)
        {
            await library.UnlinkAnnotationAsync(mark);
            vm.Message="已解除引用，批注和笔记文字均保留。";
        }
        else
        {
            var p=await library.GetAsync(mark.PaperId)??throw new WorkbenchException(Failure.TargetChanged);
            string note=p.Fields.Note;
            string content=mark.Content==""?(mark.IsInk?"画笔批注":"区域批注"):mark.Content;
            await library.LinkAnnotationAsync(mark,note,note+(note==""?"":"\n\n")+$"第 {mark.PageNo} 页  ·  {content}");
            await ReloadCatalogAsync(mark.PaperId);
        }
        await LoadMarksAsync(mark.PaperId);
    }
}
