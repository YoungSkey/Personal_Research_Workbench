using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ResearchWorkbench.Application;
using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Infrastructure;

public sealed partial class Library
{
    private static bool ColorAllowed(string value)=>value is "Gold" or "Blue" or "Mint" or "Rose";
    private static void RefreshText(Catalog db,string id)
    {
        db.Database.ExecuteSql($"DELETE FROM SearchFts WHERE rowid=(SELECT RowKey FROM SearchDocument WHERE PaperId={id})");
        db.Database.ExecuteSql($"INSERT INTO SearchFts(rowid,PaperId,Title,Authors,Identifiers,Notes) SELECT * FROM IndexedDocument WHERE PaperId={id}");
    }

    private static Annotation[] Marks(Catalog db,string id)=>db.Database.SqlQuery<Annotation>($"""
        SELECT m.Id,a.PaperId,m.AttachmentId,m.PageNo,m.Scale,m.Rotation,m.Geometry,m.Kind,m.Quote,m.Comment,m.Color,m.Revision,
          (SELECT count(*) FROM NoteAnnotation WHERE AnnotationId=m.Id) Links
        FROM Annotation m JOIN Attachment a ON m.AttachmentId=a.Id JOIN Paper p ON a.PaperId=p.Id
        WHERE a.PaperId={id} AND p.DeletedAt IS NULL ORDER BY m.CreatedAt DESC,m.Id
        """).ToArray();

    public Task<Annotation[]> AnnotationsAsync(string paperId)=>RunAsync(db=>Marks(db,paperId),false);

    public Task AddAnnotationAsync(MarkInput input)=>RunAsync(db=>{
        var pos=input.Location;
        if(!input.Geometry.Valid || ((input.Geometry.Ink!=null || input.Geometry.Bookmark) && input.Kind!="Area") ||
            (input.Geometry.Bookmark && string.IsNullOrWhiteSpace(input.Comment)) ||
            !ColorAllowed(input.Color) || input.Quote.Length>2048 || input.Comment.Length>4000 ||
            input.Kind is not ("Text" or "Area") || input.Kind=="Text" && string.IsNullOrWhiteSpace(input.Quote) ||
            pos.Scale is not (>=0.25 and <=4) || pos.Rotation is not (0 or 90 or 180 or 270))
            throw new WorkbenchException(Failure.InvalidInput);
        var a=db.Attachment.Find(input.AttachmentId);
        if(a==null || a.PaperId!=input.PaperId || !db.Paper.Any(p=>p.Id==a.PaperId && p.DeletedAt==null))
            throw new WorkbenchException(Failure.TargetChanged);
        if(pos.Page<1 || pos.Page>a.PageCount)throw new WorkbenchException(Failure.InvalidInput);
        if(Previous(db,input.Id,input)!=null)return true;
        var now=Keys.Now;
        db.Database.ExecuteSql($"""
            INSERT INTO Annotation VALUES({input.Id},{a.Id},{pos.Page},{pos.Scale},{pos.Rotation},
              {JsonSerializer.Serialize(input.Geometry)},{input.Kind},{input.Quote},{input.Comment},{input.Color},1,{now},{now})
            """);
        RefreshText(db,a.PaperId);
        db.LibraryInfo.Single().DataRevision++;
        Receipt(db,input.Id,"Annotate",input,input.Id);
        return true;
    },true);

    private static void RequireMark(Catalog db,Annotation mark)
    {
        var actual=Marks(db,mark.PaperId).SingleOrDefault(x=>x.Id==mark.Id);
        if(actual!=mark)throw new WorkbenchException(Failure.RevisionConflict);
    }
    public Task EraseInkAsync(Annotation[] strokes)=>RunAsync(db=>{
        if(strokes.Length is 0 or >256)throw new WorkbenchException(Failure.InvalidInput);
        var first=strokes[0];
        var actual=Marks(db,first.PaperId).ToDictionary(m=>m.Id);
        foreach(var mark in strokes)
        {
            if(!actual.TryGetValue(mark.Id,out var saved) || saved!=mark)
                throw new WorkbenchException(Failure.RevisionConflict);
            if(mark.AttachmentId!=first.AttachmentId || mark.PageNo!=first.PageNo ||
                !mark.IsInk || mark.Links>0 || mark.Comment!="" || mark.Quote!="")
                throw new WorkbenchException(Failure.InvalidInput);
        }
        foreach(var mark in strokes.DistinctBy(m=>m.Id))
            db.Database.ExecuteSql($"DELETE FROM Annotation WHERE Id={mark.Id}");
        db.LibraryInfo.Single().DataRevision++;
        return true;
    },true);

    public Task ChangeAnnotationAsync(Annotation current,string? comment,string color)=>RunAsync(db=>{
        RequireMark(db,current);
        if(comment==null)db.Database.ExecuteSql($"DELETE FROM Annotation WHERE Id={current.Id}");
        else
        {
            if(comment.Length>4000 || !ColorAllowed(color) || current.IsBookmark && string.IsNullOrWhiteSpace(comment))throw new WorkbenchException(Failure.InvalidInput);
            db.Database.ExecuteSql($"UPDATE Annotation SET Comment={comment},Color={color},Revision=Revision+1,UpdatedAt={Keys.Now} WHERE Id={current.Id}");
        }
        RefreshText(db,current.PaperId);
        db.LibraryInfo.Single().DataRevision++;
        return true;
    },true);

    public Task LinkAnnotationAsync(Annotation mark,string original,string updated)=>RunAsync(db=>{
        RequireMark(db,mark);
        var p=db.Paper.Find(mark.PaperId)!;
        var fields=View(db,p).Fields;
        if(fields.Note!=original || mark.Links>0)throw new WorkbenchException(Failure.RevisionConflict);
        if(updated.Length is 0 or >64002)throw new WorkbenchException(Failure.InvalidInput);
        SetNote(db,p.Id,updated);
        db.Database.ExecuteSql($"""
            INSERT INTO NoteAnnotation SELECT Id,{mark.Id},coalesce((SELECT max(Position)+1 FROM NoteAnnotation),0)
            FROM Note WHERE PaperId={p.Id}
            """);
        Index(db,p.Id,fields with {Note=updated});
        Touch(db,p);
        db.LibraryInfo.Single().DataRevision++;
        return true;
    },true);

    public Task UnlinkAnnotationAsync(Annotation mark)=>RunAsync(db=>{
        RequireMark(db,mark);
        db.Database.ExecuteSql($"DELETE FROM NoteAnnotation WHERE AnnotationId={mark.Id}");
        db.LibraryInfo.Single().DataRevision++;
        return true;
    },true);

    public Task SaveDraftAsync(LocalDraft draft)=>RunAsync(db=>{
        if(draft.Kind is not ("Note" or "Citation") || draft.Body.Length>1000000 || draft.Id.Length is <1 or >128 ||
            draft.Kind=="Note" && draft.PaperId==null)throw new WorkbenchException(Failure.InvalidInput);
        if(draft.PaperId!=null && !db.Paper.Any(p=>p.Id==draft.PaperId && p.DeletedAt==null))
            throw new WorkbenchException(Failure.TargetChanged);
        var changed=db.Database.ExecuteSql($"""
            INSERT INTO Draft VALUES({draft.Id},{draft.Kind},{draft.PaperId},{draft.BaseRevision},{draft.Body},{draft.SavedAt})
            ON CONFLICT(Id) DO UPDATE SET Body=excluded.Body,SavedAt=excluded.SavedAt,BaseRevision=excluded.BaseRevision
            WHERE Draft.SavedAt<=excluded.SavedAt AND Draft.Kind=excluded.Kind AND Draft.PaperId IS excluded.PaperId
            """);
        if(changed==0)throw new WorkbenchException(Failure.RevisionConflict);
        db.LibraryInfo.Single().DataRevision++;
        return true;
    },true);
    public Task<LocalDraft[]> DraftsAsync()=>RunAsync(db=>db.Database.SqlQueryRaw<LocalDraft>(
        "SELECT * FROM Draft ORDER BY SavedAt DESC").ToArray(),false);
    public Task RemoveDraftAsync(string id,long savedAt)=>RunAsync(db=>{
        if(db.Database.ExecuteSql($"DELETE FROM Draft WHERE Id={id} AND SavedAt={savedAt}")>0)
            db.LibraryInfo.Single().DataRevision++;
        return true;
    },true);

    internal const string PopulateSearch="""
        INSERT INTO SearchDocument(PaperId,Title,Authors,Identifiers,Notes)
        SELECT p.Id,p.Title,
          coalesce((SELECT group_concat(DisplayName,'; ' ORDER BY Position) FROM PaperAuthor WHERE PaperId=p.Id),''),
          coalesce((SELECT NormalizedValue FROM Identifier WHERE PaperId=p.Id AND Kind='DOI' LIMIT 1),''),
          coalesce((SELECT group_concat(Body,char(10) ORDER BY CreatedAt) FROM Note WHERE PaperId=p.Id),'')
        FROM Paper p WHERE p.DeletedAt IS NULL;
        INSERT INTO SearchFts(SearchFts) VALUES('integrity-check');
        """;
    public Task<int> RebuildSearchAsync(CancellationToken token=default)=>RunAsync(db=>{
        db.Database.ExecuteSqlRaw("DELETE FROM SearchDocument; DELETE FROM SearchFts;");
        token.ThrowIfCancellationRequested();
        db.Database.ExecuteSqlRaw(PopulateSearch);
        var count=db.Paper.Count(x=>x.DeletedAt==null);
        Check(db.Database.SqlQueryRaw<int>("SELECT count(*) AS Value FROM SearchFts").Single()==count);
        token.ThrowIfCancellationRequested();
        return count;
    },true,token);
}
