using System.Text.Json;
using System.Windows.Controls;
namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private sealed record NoteContent(string Original,string Text,string State);
    private sealed record CitationContent(Citation Fields,string Year,string? Project,string[]? Projects=null,string? Tags=null,
        bool ImportPreview=false,string? PreviewId=null,bool PreviewPdf=false);
    private readonly Dictionary<string,LocalDraft> noteDrafts=[];
    private readonly Dictionary<string,LocalDraft> pendingCitations=[];
    private readonly SemaphoreSlim draftWriter=new(1);
    private LocalDraft? citationDraft;
    private long stamp;
    private long Timestamp()=>stamp=Math.Max(Keys.Now,stamp+1);

    private async Task RefreshDraftCountAsync()
    {
        int count=(await library.DraftsAsync()).Length;
        DraftButton.Content=count==0?"查看草稿":$"查看草稿  ·  {count}";
        if(count>0 && !exiting)vm.Message=$"有 {count} 份未提交草稿，可在设置中恢复。";
    }
    private void BeginCitationDraft()
    {
        citationDraft=new(Keys.New(),"Citation",editing?.Id,editing?.Revision,"",Timestamp());
        DraftStatus.Text="编辑后自动保留草稿，确认保存后才写入文献库。";
    }
    private void TrackCitation(string? field)
    {
        if(citationDraft==null || saving || pane!=3 || field is not ("Title" or "Authors" or "Year" or "Venue" or "Volume"
            or "Issue" or "Pages" or "Note" or "Doi" or "AbstractText" or "CitationProjectIds" or "CitationTags"))return;
        var fields=new Citation(vm.Title,vm.Authors,null,vm.Doi,vm.Note,vm.EditSource,vm.Venue,vm.Volume,vm.Issue,vm.Pages,vm.AbstractText);
        var row=citationDraft=citationDraft with {Body=JsonSerializer.Serialize(new CitationContent(fields,vm.Year,vm.CitationProjectId,vm.CitationProjectIds,vm.CitationTags,revising!=null || batchManual,revising?.QueueId,revising?.Pdf==true)),SavedAt=Timestamp()};
        pendingCitations[row.Id]=row;
        DraftStatus.Text="编辑中…";
        Run(async ()=>{
            await Task.Delay(220);
            if(!exiting && pendingCitations.GetValueOrDefault(row.Id)==row)await PersistCitationsAsync();
        });
    }
    private async Task PersistCitationsAsync()
    {
        await draftWriter.WaitAsync();
        try
        {
            foreach(var row in pendingCitations.Values.ToArray())
            {
                await library.SaveDraftAsync(row);
                if(pendingCitations.GetValueOrDefault(row.Id)==row)pendingCitations.Remove(row.Id);
                if(citationDraft==row)DraftStatus.Text="草稿已保存到本地";
            }
        }
        catch{DraftStatus.Text="草稿尚未保存，请复制内容或重试。";throw;}
        finally{draftWriter.Release();}
    }
    private async Task CompleteCitationAsync()
    {
        if(citationDraft is not {} row)return;
        citationDraft=null;
        pendingCitations.Remove(row.Id);
        await draftWriter.WaitAsync();
        try{await library.RemoveDraftAsync(row.Id,row.SavedAt);}
        finally{draftWriter.Release();}
    }

    private LocalDraft NoteSnapshot(string id,int? revision)
    {
        var draft=edits[id];
        var previous=noteDrafts.GetValueOrDefault(id);
        var body=JsonSerializer.Serialize(new NoteContent(draft.Original,draft.Text,draft.State));
        return noteDrafts[id]=new(previous?.Id??Keys.New(),"Note",id,revision,body,Timestamp());
    }
    private async Task RememberDraftsAsync()
    {
        await writing.WaitAsync();
        try
        {
            foreach(var row in noteDrafts.Values.ToArray())await library.SaveDraftAsync(row);
        }
        catch{NoteStatus.Text="草稿未能写入，请复制文字并重试。";throw;}
        finally{writing.Release();}
    }
    private async Task PreserveEditsAsync()
    {
        await PersistCitationsAsync();
        try{await FlushNotesAsync();}
        catch(WorkbenchException ex) when(ex.Code==Failure.RevisionConflict)
        {
            await RememberDraftsAsync();
            vm.Message="笔记有冲突，两份内容均已保留。下次可从设置恢复。";
        }
    }
    private void RecoverDraft(object s,RoutedEventArgs e)=>Run(async ()=>{
        if(InTrash || saving || batchBusy)return;
        await PersistCitationsAsync();
        await RememberDraftsAsync();
        var available=await library.DraftsAsync();
        if(pane==1 || s==RecoverNoteDraft)available=available.Where(x=>x.Kind=="Note" && x.PaperId==vm.Current?.Id).ToArray();
        if(available.Length==0){vm.Message="当前没有未提交草稿。";return;}
        string Label(LocalDraft row)
        {
            string title=catalog.FirstOrDefault(x=>x.Id==row.PaperId)?.Title??"未收录";
            if(row.Kind=="Citation")title=JsonSerializer.Deserialize<CitationContent>(row.Body)?.Fields.Title??title;
            return $"{DateTimeOffset.FromUnixTimeMilliseconds(row.SavedAt).LocalDateTime:g}  ·  {(row.Kind=="Citation"?"题录":"笔记")}  ·  {title}";
        }
        var dialog=new LibraryDialog(this,"本地草稿","恢复前会检查原条目是否有更新。","查看与恢复","放弃所选草稿"){Height=320};
        dialog.Choose("按最后编辑时间排列",available.Select(Label).ToArray());
        if(dialog.ShowDialog()!=true || dialog.Choice.SelectedIndex<0)return;
        var row=available[dialog.Choice.SelectedIndex];
        if(dialog.AlternateChosen)
        {
            if(MessageBox.Show(this,"确定放弃这份草稿？已保存的文献保持不变。","放弃草稿",
                MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
            await library.RemoveDraftAsync(row.Id,row.SavedAt);
            if(row.PaperId is {} key && noteDrafts.GetValueOrDefault(key)==row)
            {edits.Remove(key);noteDrafts.Remove(key);await ReloadCatalogAsync(key);}
            await RefreshDraftCountAsync();
        }
        else await RestoreDraftAsync(row);
    });
    private async Task RestoreDraftAsync(LocalDraft row)
    {
        var paper=row.PaperId==null?null:await library.GetAsync(row.PaperId);
        if(row.PaperId!=null && paper==null){vm.Message="请先从回收站恢复对应文献。";return;}
        bool conflict=paper!=null && paper.Revision!=row.BaseRevision;
        if(row.Kind=="Note" && paper!=null)
        {
            var draft=JsonSerializer.Deserialize<NoteContent>(row.Body)!;
            if(conflict || paper.Fields.Note!=draft.Original)
            {
                var dialog=new LibraryDialog(this,"核对笔记冲突","库中内容已变化。可复制或修改草稿，取消会保留双方内容。","使用上方文本","追加到现有笔记"){Height=620};
                dialog.TextInputField("本地草稿",draft.Text);
                dialog.Input.MaxLength=64002;
                dialog.Input.AcceptsReturn=true;
                dialog.Input.TextWrapping=TextWrapping.Wrap;
                dialog.Input.VerticalContentAlignment=VerticalAlignment.Top;
                dialog.Input.Height=165;
                dialog.Input.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
                dialog.Summary.Text="当前笔记\n"+paper.Fields.Note;
                if(dialog.ShowDialog()!=true)return;
                draft=draft with {Text=(dialog.AlternateChosen?paper.Fields.Note+"\n\n":"")+dialog.Input.Text,State=paper.ReadingState};
            }
            if(draft.Text.Length>64002)throw new WorkbenchException(Failure.TooLarge);
            noteDrafts[paper.Id]=row;
            edits[paper.Id]=(paper.Fields.Note,draft.Text,draft.State);
            NoteSnapshot(paper.Id,paper.Revision);
            await FlushNotesAsync();
            if(pane==1 && vm.Current?.Id==paper.Id){await SyncChangesAsync(paper.Id);ShowNotes(this,new());}
            else {Navigate(0);SelectFilter("all");await ReloadCatalogAsync(paper.Id);}
            vm.Message="笔记已恢复。";
        }
        else if(row.Kind=="Citation")
        {
            var draft=JsonSerializer.Deserialize<CitationContent>(row.Body)!;
            if(conflict)
            {
                var compare=new LibraryDialog(this,"题录已更新","草稿将作为新条目校对，原记录保持不变。","作为新题录打开");
                compare.Summary.Text="当前题录\n"+paper!.Title+"  "+paper.Fields.Authors+"\n"+paper.Fields.Note+
                    "\n\n本地草稿\n"+draft.Fields.Title+"  "+draft.Fields.Authors+"\n"+draft.Fields.Note;
                if(compare.ShowDialog()!=true)return;
            }
            vm.Reset();
            vm.Scope=vm.Projects.FirstOrDefault(p=>p.Id==draft.Project);
            if(draft.ImportPreview && paper==null)
            {
                if(batchBusy){vm.Message="请等待当前导入完成后恢复草稿。";return;}
                // A recovered pre-import edit still belongs to the preview queue. Reattach a
                // source only if its original preview (including its digest) is still in memory.
                BatchClick(this,new());
                revising=batch.FirstOrDefault(c=>c.CanEdit && c.QueueId==draft.PreviewId);
                batchManual=revising==null;
            }
            Edit(draft.Fields,conflict?null:paper?.Review,projectIds:draft.Projects??(!conflict && paper!=null?paper.Projects:draft.Project is {} id?[id]:[]));
            citationDraft=null;
            vm.Year=draft.Year;
            if(draft.Tags!=null)vm.CitationTags=draft.Tags;
            citationDraft=row;
            DraftStatus.Text=draft.ImportPreview && draft.PreviewPdf && revising==null?
                "已恢复题录草稿。原文件不在当前预览列表；本项仅恢复题录，需重新核对全文。":"已恢复草稿，请核对后保存。";
        }
    }
}
