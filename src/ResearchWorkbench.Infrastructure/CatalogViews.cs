using Microsoft.EntityFrameworkCore;
using ResearchWorkbench.Application;
using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Infrastructure;

public sealed partial class Library
{
    public Task<ProjectRef> CreateProjectAsync(string name,string? parentId=null,string description="",string color="#527CA8") => RunAsync(db =>
    {
        name=name.Trim();
        if (name.Length is 0 or >100 || db.Project.Any(p=>p.Name==name && p.ParentId==parentId) ||
            parentId!=null && !db.Project.Any(p=>p.Id==parentId))
            throw new WorkbenchException(Failure.InvalidInput);
        ValidateProjectAppearance(description,color);
        var item=new Project{Name=name,ParentId=parentId,Description=description.Trim(),Color=color.ToUpperInvariant()};
        db.Project.Add(item);
        db.LibraryInfo.Single().DataRevision++;
        return new ProjectRef(item.Id,item.Name,parentId){Description=item.Description,Color=item.Color};
    },true);

    // Project the library in a single read. Deleted rows no longer have a SearchDocument.
    private sealed class CatalogRow
    {
        public string Id {get;set;}="";
        public int Revision {get;set;}
        public string Title {get;set;}="";
        public string Venue {get;set;}="";
        public string Volume {get;set;}="";
        public string Issue {get;set;}="";
        public string Pages {get;set;}="";
        public string Abstract {get;set;}="";
        public int? Year {get;set;}
        public string ReadingState {get;set;}="";
        public string? Authors {get;set;}
        public string? Notes {get;set;}
        public string? Identifiers {get;set;}
        public string? Provider {get;set;}
        public string? Projects {get;set;}
        public string? Attachment {get;set;}
        public int AttachmentCount {get;set;}
        public int? Rotation {get;set;}
        public string? Extracts {get;set;}
        public string? AllIds {get;set;}
        public string? RelativePath {get;set;}
        public long? ByteLength {get;set;}
        public int? PageCount {get;set;}
        public int? PageNo {get;set;}
        public double? Scale {get;set;}
        public double? OffsetX {get;set;}
        public double? OffsetY {get;set;}
        public long? LastReadAt {get;set;}
        public long? DeletedAt {get;set;}
    }

    public Task<PaperView[]> ListAsync(bool trash,CancellationToken token=default) => RunAsync(db =>
    {
        var rows=db.Database.SqlQuery<CatalogRow>($"""
            SELECT p.Id,p.Revision,p.Title,p.Year,p.Venue,p.Volume,p.Issue,p.Pages,p.Abstract,p.ReadingState,p.DeletedAt,
                coalesce(s.Authors,(SELECT group_concat(DisplayName,'; ' ORDER BY Position) FROM PaperAuthor WHERE PaperId=p.Id)) Authors,
                coalesce(s.Identifiers,(SELECT NormalizedValue FROM Identifier WHERE PaperId=p.Id AND Kind='DOI' LIMIT 1)) Identifiers,
                coalesce(s.Notes,(SELECT group_concat(Body,char(10)) FROM Note WHERE PaperId=p.Id)) Notes,
                (SELECT Provider FROM Source WHERE PaperId=p.Id AND Role='Discovery' LIMIT 1) Provider,
                (SELECT group_concat(ProjectId) FROM PaperProject WHERE PaperId=p.Id) Projects,
                (SELECT count(*) FROM Attachment WHERE PaperId=p.Id) AttachmentCount,
                (SELECT group_concat(m.Quote||char(10)||m.Comment,char(10)) FROM Attachment aa JOIN Annotation m ON m.AttachmentId=aa.Id WHERE aa.PaperId=p.Id) Extracts,
                (SELECT group_concat(NormalizedValue,char(10)) FROM Identifier WHERE PaperId=p.Id) AllIds,
                a.Id Attachment,a.PageCount,f.RelativePath,f.ByteLength,
                r.PageNo,r.Scale,r.OffsetX,r.OffsetY,r.LastReadAt,r.Rotation
            FROM Paper p LEFT JOIN SearchDocument s ON s.PaperId=p.Id
            LEFT JOIN Attachment a ON a.PaperId=p.Id AND a.Role='Main'
            LEFT JOIN FileObject f ON f.Id=a.FileObjectId AND f.IntegrityState='Ok'
            LEFT JOIN ReadingPosition r ON r.AttachmentId=a.Id
            WHERE (p.DeletedAt IS NOT NULL)={trash}
            ORDER BY p.DeletedAt DESC,p.UpdatedAt DESC,p.Id,(a.Id=p.DefaultAttachmentId) DESC,a.CreatedAt DESC
            """).AsEnumerable();
        var result=new Dictionary<string,PaperView>();
        foreach(var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if(result.TryGetValue(row.Id,out var old) && old.AttachmentId!=null)continue;
            bool available=row.RelativePath!=null && new FileInfo(Inside(row.RelativePath)) is { Exists:true } file
                && file.Length==row.ByteLength && row.PageCount>0;
            if(old!=null && !available)continue;
            var citation=new Citation(row.Title,row.Authors??"",row.Year,row.Identifiers??"",row.Notes??"",
                Enum.TryParse<Site>(row.Provider,out var provider)?provider:Site.Local,row.Venue,row.Volume,row.Issue,row.Pages,row.Abstract);
            result[row.Id]=new(row.Id,row.Revision,citation,available?row.Attachment:null,
                (row.Projects??"").Split(',',StringSplitOptions.RemoveEmptyEntries),
                available && row.PageNo is int page?new(page,row.Scale??1,row.OffsetX??0,row.OffsetY??0,row.Rotation??0):null)
            {
                Pages=available?row.PageCount!.Value:0,Bytes=available?row.ByteLength!.Value:0,
                Extracts=row.Extracts??"",Identifiers=row.AllIds??"",
                ReadingState=row.ReadingState,LastRead=row.LastReadAt,Deleted=row.DeletedAt,AttachmentCount=row.AttachmentCount
            };
        }
        return result.Values.ToArray();
    },false,token);

    public Task UpdateReadingAsync(string id,string originalNote,string note,string state) => RunAsync(db =>
    {
        if(state is not ("Unread" or "Reading" or "Read" or "Paused") || note.Length>64002)
            throw new WorkbenchException(Failure.InvalidInput);
        var paper=db.Paper.SingleOrDefault(p=>p.Id==id && p.DeletedAt==null)
            ?? throw new WorkbenchException(Failure.TargetChanged);
        if(note!=originalNote)
        {
            var existing=db.Database.SqlQuery<string>($"SELECT Body AS Value FROM Note WHERE PaperId={id}").ToArray();
            if(existing.Length>1 || (existing.SingleOrDefault()??"")!=originalNote)
                throw new WorkbenchException(Failure.RevisionConflict);
            long now=Keys.Now;
            if(existing.Length==0)
                db.Database.ExecuteSql($"INSERT INTO Note VALUES({Keys.New()},{now},{now},1,{id},{note})");
            else
                db.Database.ExecuteSql($"UPDATE Note SET Body={note},UpdatedAt={now},Revision=Revision+1 WHERE PaperId={id}");
            Touch(db,paper);
            // The current schema has FTS triggers for INSERT and DELETE only.
            db.Database.ExecuteSql($"DELETE FROM SearchFts WHERE rowid=(SELECT RowKey FROM SearchDocument WHERE PaperId={id})");
            db.Database.ExecuteSql($"UPDATE SearchDocument SET Notes={note} WHERE PaperId={id}");
            db.Database.ExecuteSql($"INSERT INTO SearchFts(rowid,PaperId,Title,Authors,Identifiers,Notes) SELECT * FROM IndexedDocument WHERE PaperId={id}");
        }
        paper.ReadingState=state;
        db.LibraryInfo.Single().DataRevision++;
        return true;
    },true);

    public Task TrashPapersAsync(Review[] papers)=>RunAsync(db=>
    {
        if(papers.Length==0 || papers.DistinctBy(p=>p.Id).Count()!=papers.Length)
            throw new WorkbenchException(Failure.InvalidInput);
        var rows=papers.Select(p=>Check(db,p)).ToArray();
        var ids=rows.Select(p=>p.Id).ToArray();
        if(db.TransferJob.Any(j=>ids.Contains(j.TargetPaperId) && j.State!="Complete" && j.State!="Failed" && j.State!="Cancelled"))
            throw new WorkbenchException(Failure.LibraryBusy);
        long now=Keys.Now;
        foreach(var row in rows)row.DeletedAt=now;
        db.LibraryInfo.Single().DataRevision++;
        return true;
    },true);

    public Task SetTrashedAsync(string id,int revision,bool deleted) => RunAsync(db =>
    {
        var paper=db.Paper.Find(id)??throw new WorkbenchException(Failure.TargetChanged);
        if(paper.Revision!=revision || (paper.DeletedAt!=null)==deleted)
            throw new WorkbenchException(Failure.RevisionConflict);
        if(deleted)
        {
            if(db.TransferJob.Any(j=>j.TargetPaperId==id && j.State!="Complete" && j.State!="Failed" && j.State!="Cancelled"))
                throw new WorkbenchException(Failure.LibraryBusy);
            paper.DeletedAt=Keys.Now; // The search_trash trigger takes care of both search indexes.
        }
        else
        {
            paper.DeletedAt=null;
            db.Database.ExecuteSql($"""
                INSERT INTO SearchDocument(PaperId,Title,Authors,Identifiers,Notes)
                SELECT Id,Title,
                  coalesce((SELECT group_concat(DisplayName,'; ') FROM (SELECT DisplayName FROM PaperAuthor WHERE PaperId={id} ORDER BY Position)),''),
                  coalesce((SELECT NormalizedValue FROM Identifier WHERE PaperId={id} AND Kind='DOI' LIMIT 1),''),
                  coalesce((SELECT group_concat(Body,char(10)) FROM Note WHERE PaperId={id}),'')
                FROM Paper WHERE Id={id}
                """);
        }
        db.LibraryInfo.Single().DataRevision++;
        return true;
    },true);
}
