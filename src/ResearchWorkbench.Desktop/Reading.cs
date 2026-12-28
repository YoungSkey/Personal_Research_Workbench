using System.Windows.Controls;
using System.Windows.Input;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private bool syncing,turning;
    private string? editorId;
    private MarkInput? selectedMark;
    private (string Id,Position Position,string Text,string Attachment)? excerpt;
    private readonly Dictionary<string,(string Original,string Text,string State)> edits=[];
    private readonly SemaphoreSlim writing=new(1);
    private int change;
    private void RefreshInspector()
    {
        if(pane>=2)return;
        var p=Inspected;
        UpdateDirectActions();
        UpdateMarkPanel(p);
        if(pane==0 || InTrash || p?.Deleted!=null)notes=false;
        Highlight(NoteTab,notes);Highlight(DetailTab,!notes);
        NoteTab.IsEnabled=p!=null && p.Deleted==null;
        Notes.Visibility=Show(p!=null && notes);
        Details.Visibility=Show(p!=null && !notes);
        var ppt=SelectedTrashedPresentation;
        TrashPptDetail.Visibility=Show(ppt!=null);
        EmptyDetail.Visibility=Show(p==null && ppt==null);
        if(ppt!=null)
        {
            TrashPptTitle.Text=ppt.Title;
            TrashPptInfo.Text=$"原文件：{ppt.OriginalName}\n格式：{ppt.Format.ToUpperInvariant()}\n大小：{ppt.Bytes/1024d/1024:0.0} MiB\n删除时间：{TrashDate(ppt.DeletedAt)}";
        }
        if(p==null){editorId=null;return;}
        syncing=true;
        try
        {
            var item=Row(p);
            Details.DataContext=item;
            bool deleted=p.Deleted!=null;
            ManageBar.Visibility=Show(!deleted);
            EditMetadata.Visibility=Visibility.Collapsed;
            MergeMetadata.Visibility=Show(pane==0);
            MoreMetadata.Text=deleted?$"删除于 {DateTimeOffset.FromUnixTimeMilliseconds(p.Deleted!.Value).LocalDateTime:g}":
                string.Join("  ",new[]{p.Fields.Volume==""?"":"卷 "+p.Fields.Volume,p.Fields.Issue==""?"":"期 "+p.Fields.Issue,p.Fields.Pages,p.Fields.Abstract}.Where(t=>t!=""));
            MoreMetadata.Visibility=Show(MoreMetadata.Text!="");
            Kind.Text=deleted?"已移至回收站":p.AttachmentId==null?"已收藏  ·  待补全文":
                !ready?"已保存 PDF  ·  阅读器不可用":"已收藏  ·  本地可读";
            bool pending=edits.TryGetValue(p.Id,out var draft);
            string body=pending?draft.Text:p.Fields.Note;
            DetailNote.Text=body==""?"暂无笔记":body;
            ReadState.SelectedIndex=Array.IndexOf(States,pending?draft.State:p.ReadingState);
            ReadState.IsEnabled=!deleted;
            ReadState.Visibility=Show(!deleted);
            ReadStateView.Visibility=Show(deleted);
            ReadStateView.Text=StateLabels[Math.Max(0,Array.IndexOf(States,p.ReadingState))];
            FileInfoText.Text=p.AttachmentId==null?"尚未添加 PDF":$"PDF   ·   {p.Pages} 页   ·   {p.Bytes/1024d:N0} KB";
            AttachmentLabel.Text="附件  "+p.AttachmentCount;
            ExtraFile.Visibility=Show(pane==0 && !deleted && p.AttachmentId!=null);
            MainAction.Content=deleted?"恢复到原课题":!ready?"查看阅读器修复说明":p.AttachmentId==null?"补充全文":pane==1?"返回阅读":
                p.Last!=null?$"继续阅读   ·   第 {p.Last.Page} 页":"打开 PDF";
            MainAction.Visibility=Show(!deleted && (pane!=1 || singleDetail));
            LastCollected.Visibility=Show(!deleted && collected?.Parent==p.Id);
            NoteTitle.Text=p.Title;
            NotePage.Text=pane==1?$"第 {reader.Position.Page} 页   /   共 {reader.Pages} 页":item.Project;
            Excerpt.Visibility=Show(excerpt?.Id==p.Id);
            if(excerpt is {} selected && selected.Id==p.Id)
            {
                ExcerptText.Text=selected.Text;
                ExcerptPage.Content="第 "+selected.Position.Page+" 页";
            }
            if(editorId!=p.Id || NoteEditor.Text!=body)
            {
                editorId=p.Id;
                NoteEditor.Text=body;
                NoteEditor.CaretIndex=body.Length;
            }
            NoteStatus.Text=pending?"尚未保存":"自动保存到本地   ·   使用 #标签 分类";
        }
        finally{syncing=false;}
    }
    private void SelectInspector(bool showNotes)
    {
        if(pane is 2 or 3 && vm.Current!=null)Navigate(1);
        if(LibraryBrowserVisible)return;
        if(pane==0 || InTrash)showNotes=false;
        resumeBrowser=false;
        singleDetail=ActualWidth<960;
        if(!singleDetail && inspectorHidden){inspectorHidden=false;SavePreferences();}
        singleNav=false;
        notes=showNotes;
        Layout();
        RefreshInspector();
        Fade(notes?Notes:Details,135,5);
        if(notes)NoteEditor.Focus();
    }
    private void ShowNotes(object s,RoutedEventArgs e)=>SelectInspector(true);
    private void ShowDetails(object s,RoutedEventArgs e)=>SelectInspector(false);
    private void NoteEdited(object s,TextChangedEventArgs e)=>QueueNote();
    private void ReadingStateClick(object s,SelectionChangedEventArgs e)=>QueueNote();
    private void QueueNote()
    {
        if(syncing || editorId==null || Inspected is not {} p || p.Id!=editorId ||
            p.Deleted!=null || ReadState.SelectedIndex<0)return;
        edits[p.Id]=(edits.TryGetValue(p.Id,out var draft)?draft.Original:p.Fields.Note,
            NoteEditor.Text,States[ReadState.SelectedIndex]);
        NoteSnapshot(p.Id,p.Revision);
        NoteStatus.Text="等待自动保存…";
        int token=++change;
        Run(async ()=>{
            await Task.Delay(180);
            if(token!=change || exiting)return;
            await RememberDraftsAsync();
            await Task.Delay(620);
            if(token==change && !exiting)await FlushNotesAsync();
        });
    }
    private void SaveNoteClick(object s,RoutedEventArgs e)=>Run(FlushNotesAsync);
    private async Task FlushNotesAsync()
    {
        await writing.WaitAsync();
        try
        {
            if(edits.Count==0)return;
            foreach(var (id,draft) in edits.ToArray())
            {
                var row=noteDrafts[id];
                await library.SaveDraftAsync(row);
                await library.UpdateReadingAsync(id,draft.Original,draft.Text,draft.State);
                await library.RemoveDraftAsync(row.Id,row.SavedAt);
                if(edits[id]==draft){edits.Remove(id);noteDrafts.Remove(id);}
                else
                {
                    edits[id]=(draft.Text,edits[id].Text,edits[id].State);
                    NoteSnapshot(id,null);
                }
                if(editorId==id)NoteStatus.Text="已保存到本地";
            }
            await ReloadCatalogAsync();
            if(editorId!=null && !edits.ContainsKey(editorId))NoteStatus.Text="已保存到本地   ·   使用 #标签 分类";
        }
        catch
        {
            NoteStatus.Text="保存失败。可重试、复制文字或打开草稿核对。";
            throw;
        }
        finally{writing.Release();}
    }
    private void AddExcerpt(object s,RoutedEventArgs e)
    {
        if(excerpt is not {} part || part.Id!=editorId)return;
        if(selectedMark is {} mark && mark.AttachmentId==part.Attachment && mark.Location==part.Position && mark.Quote==part.Text)
        {
            Run(async ()=>{
                await library.AddAnnotationAsync(mark);
                var saved=(await library.AnnotationsAsync(mark.PaperId)).Single(m=>m.Id==mark.Id);
                if(saved.Links==0)await LinkMarkAsync(saved);
                if(selectedMark==mark){selectedMark=null;excerpt=null;RefreshInspector();}
            });
            return;
        }
        NoteEditor.AppendText((NoteEditor.Text==""?"":"\n\n")+$"第 {part.Position.Page} 页  ·  {part.Text}");
        NoteEditor.Focus();
        NoteEditor.CaretIndex=NoteEditor.Text.Length;
        NoteEditor.ScrollToEnd();
    }
    private void JumpExcerpt(object s,RoutedEventArgs e)
    {
        if(excerpt is {} part && part.Id==editorId && Inspected is {} p)Run(async ()=>
        {
            var version=(await library.VersionsAsync(p.Id)).SingleOrDefault(v=>v.Id==part.Attachment)
                ??throw new WorkbenchException(Failure.FileMissing);
            await OpenVersionAsync(p,version,part.Position);
        });
    }
    private void UpdateReaderTools()
    {
        turning=true;
        try
        {
            int page=reader.Position.Page;
            vm.PageLabel=$"第 {page} 页   /   共 {reader.Pages} 页";
            PageBox.Text=page.ToString();
            PageTotal.Text="/ "+reader.Pages;
            ScaleLabel.Text=$"{reader.Position.Scale*100:0}%";
            ReadingProgress.Value=100d*page/reader.Pages;
            if(Contents.Items.Count!=reader.Pages)
                Contents.ItemsSource=Enumerable.Range(1,reader.Pages).Select(n=>new{Page=n,Label=$"第 {n} 页"}).ToArray();
            Contents.SelectedIndex=page-1;
            Contents.ScrollIntoView(Contents.SelectedItem);
        }
        finally{turning=false;}
    }
    private void ContentsClick(object s,SelectionChangedEventArgs e)
    {
        if(!turning && Contents.SelectedIndex>=0)Move(Contents.SelectedIndex+1-reader.Position.Page,0);
    }
    private void PageKey(object s,KeyEventArgs e)
    {
        if(e.Key!=Key.Enter)return;
        e.Handled=true;
        if(e.IsRepeat)return;
        if(int.TryParse(PageBox.Text,out int n) && n>0 && n<=reader.Pages)Move(n-reader.Position.Page,0);
        else PageBox.Text=reader.Position.Page.ToString();
    }
    private void FindInPdf(object s,RoutedEventArgs e)=>Run(async ()=>{
        Reader.Focus();
        await Reader.CoreWebView2.ExecuteScriptAsync("window.findInPage?.()");
    });
}
