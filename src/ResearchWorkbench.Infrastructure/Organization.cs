using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;
using ResearchWorkbench.Application;
using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Infrastructure;

public sealed partial class Library
{
    private static Paper Check(Catalog db,Review expected,bool trash=false)
    {
        var paper=db.Paper.Find(expected.Id);
        if(paper==null || (paper.DeletedAt!=null)!=trash)throw new WorkbenchException(Failure.TargetChanged);
        if(paper.Revision!=expected.Revision)throw new WorkbenchException(Failure.RevisionConflict);
        return paper;
    }
    private static void Touch(Catalog db,Paper p) => db.Entry(p).Property(x=>x.UpdatedAt).IsModified=true;

    public Task MovePapersAsync(Review[] papers,ProjectRef? source,ProjectRef target)=>RunAsync(db=>
    {
        if(papers.Length==0 || papers.DistinctBy(p=>p.Id).Count()!=papers.Length)
            throw new WorkbenchException(Failure.InvalidInput);
        if(db.Project.Find(target.Id)?.Revision!=target.Revision ||
            source!=null && db.Project.Find(source.Id)?.Revision!=source.Revision)
            throw new WorkbenchException(Failure.TargetChanged);
        if(source?.Id==target.Id)return false;
        var rows=papers.Select(x=>Check(db,x)).ToArray();
        foreach(var row in rows)
        {
            if(source!=null && db.Database.ExecuteSql($"DELETE FROM PaperProject WHERE PaperId={row.Id} AND ProjectId={source.Id}")!=1)
                throw new WorkbenchException(Failure.TargetChanged);
            int added=db.Database.ExecuteSql($"INSERT OR IGNORE INTO PaperProject VALUES({row.Id},{target.Id},{Keys.Now})");
            if(added!=0 || source!=null)Touch(db,row);
        }
        db.LibraryInfo.Single().DataRevision++;
        return true;
    },true);

    private static void ValidateProjectAppearance(string description,string color)
    {
        if(description.Length>2000 || !Regex.IsMatch(color,@"\A#[0-9a-fA-F]{6}\z"))
            throw new WorkbenchException(Failure.InvalidInput);
    }

    public Task ChangeProjectAsync(ProjectRef project,string name,string? parentId,bool delete=false,string? description=null,string? color=null)=>RunAsync(db=>
    {
        var item=db.Project.Find(project.Id)??throw new WorkbenchException(Failure.TargetChanged);
        if(item.Revision!=project.Revision) throw new WorkbenchException(Failure.RevisionConflict);
        string id=item.Id;
        if(delete)
        {
            if(db.TransferJob.Any(j=>j.TargetProjectId==id && j.State!="Complete" && j.State!="Cancelled" && j.State!="Failed"))
                throw new WorkbenchException(Failure.LibraryBusy);
            var children=db.Project.Where(p=>p.ParentId==id).ToList();
            foreach(var child in children)
            {
                if(db.Project.Any(p=>p.ParentId==item.ParentId && p.Name==child.Name && p.Id!=id))
                    throw new WorkbenchException(Failure.InvalidInput);
            }
            // Free the sibling name before promoting a child with the same name.
            item.Name=Keys.New();
            db.SaveChanges();
            foreach(var child in children) child.ParentId=item.ParentId;
            db.Database.ExecuteSql($"UPDATE Paper SET Revision=Revision+1, UpdatedAt={Keys.Now} WHERE Id IN (SELECT PaperId FROM PaperProject WHERE ProjectId={id})");
            db.Database.ExecuteSql($"DELETE FROM PaperProject WHERE ProjectId={id}");
            db.SaveChanges();
            db.Project.Remove(item);
        }
        else
        {
            name=name.Trim();
            if(name.Length is 0 or >100 || db.Project.Any(p=>p.Id!=id && p.ParentId==parentId && p.Name==name))
                throw new WorkbenchException(Failure.InvalidInput);
            var visited=new HashSet<string>{id};
            for(var ancestor=parentId;ancestor!=null;)
            {
                if(!visited.Add(ancestor))throw new WorkbenchException(Failure.InvalidInput);
                ancestor=(db.Project.Find(ancestor)??throw new WorkbenchException(Failure.TargetChanged)).ParentId;
            }
            item.ParentId=parentId;
            item.Name=name;
            ValidateProjectAppearance(description??item.Description,color??item.Color);
            if(description!=null)item.Description=description.Trim();
            if(color!=null)item.Color=color.ToUpperInvariant();
        }
        db.LibraryInfo.Single().DataRevision++;
        return true;
    },true);

    public Task OrganizeAsync(Review[] papers,string? projectId,bool remove,string? tag=null)=>RunAsync(db=>
    {
        if(papers.Length==0 || (projectId==null && tag==null) ||
            projectId!=null && db.Project.Find(projectId)==null)throw new WorkbenchException(Failure.TargetChanged);
        if(tag!=null && !Regex.IsMatch(tag,@"\A[\p{L}\p{N}_-]{1,32}\z"))throw new WorkbenchException(Failure.InvalidInput);
        var selected=papers.Select(x=>Check(db,x)).ToArray();
        foreach(var p in selected)
        {
            if(projectId!=null)
            {
                var count=remove?db.Database.ExecuteSql($"DELETE FROM PaperProject WHERE PaperId={p.Id} AND ProjectId={projectId}"):
                    db.Database.ExecuteSql($"INSERT OR IGNORE INTO PaperProject VALUES({p.Id},{projectId},{Keys.Now})");
                if(count>0)Touch(db,p);
            }
            if(tag==null)continue;
            var fields=View(db,p).Fields;
            string pattern=@"(?<!\S)#"+Regex.Escape(tag)+@"(?![\p{L}\p{N}_-])";
            string note=remove?Regex.Replace(fields.Note,pattern,""):Regex.IsMatch(fields.Note,pattern)?fields.Note:
                fields.Note+(fields.Note==""?"":"\n")+"#"+tag;
            if(note==fields.Note)continue;
            SetNote(db,p.Id,note);
            Index(db,p.Id,fields with {Note=note});
            Touch(db,p);
        }
        db.LibraryInfo.Single().DataRevision++;
        return true;
    },true);

    private static void SetNote(Catalog db,string id,string body)
    {
        if(body.Length>64002) throw new WorkbenchException(Failure.InvalidInput);
        long now=Keys.Now;
        var count=db.Database.ExecuteSql($"UPDATE Note SET Body={body},UpdatedAt={now},Revision=Revision+1 WHERE PaperId={id}");
        if(count>1)throw new WorkbenchException(Failure.RevisionConflict);
        if(count==0 && body!="")db.Database.ExecuteSql($"INSERT INTO Note VALUES({Keys.New()},{now},{now},1,{id},{body})");
    }

    private static void Index(Catalog db,string id,Citation c)
    {
        db.Database.ExecuteSql($"DELETE FROM SearchDocument WHERE PaperId={id}");
        db.Database.ExecuteSql($"INSERT INTO SearchDocument(PaperId,Title,Authors,Identifiers,Notes) VALUES({id},{c.Title},{c.Authors},{Terms.Doi(c.Doi)},{c.Note})");
    }

    private static readonly string[] EditableFields=["Title","Authors","Year","Venue","Doi","Volume","Issue","Pages","Abstract"];

    private static void SetMetadata(Catalog db,Paper p,Citation c,bool merge)
    {
        var doi=Terms.Doi(c.Doi);
        var names=c.Authors.Split([';','；'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        if(!Terms.CanSearch(c.Title) || c.Year is <1000 or >9999 ||
            (doi!="" && !Regex.IsMatch(doi,@"^10\.[0-9]{4,9}/[^?#\s]+$")))throw new WorkbenchException(Failure.InvalidInput);
        p.Title=c.Title.Trim();
        p.TitleKey=Terms.Key(p.Title);
        p.Year=c.Year;
        p.Venue=c.Venue.Trim();
        p.Volume=c.Volume;
        p.Issue=c.Issue;
        p.Pages=c.Pages;
        p.Abstract=c.Abstract;
        Touch(db,p);
        db.Database.ExecuteSql($"DELETE FROM PaperAuthor WHERE PaperId={p.Id}");
        for(int n=0;n<names.Length;n++)db.Database.ExecuteSql($"INSERT INTO PaperAuthor VALUES({p.Id},{n},{names[n]})");
        if(merge)
            db.Database.ExecuteSql($"UPDATE OR IGNORE Identifier SET Kind='AlternateDOI' WHERE PaperId={p.Id} AND Kind='DOI'");
        db.Database.ExecuteSql($"DELETE FROM Identifier WHERE PaperId={p.Id} AND (Kind='DOI' OR (Kind='AlternateDOI' AND NormalizedValue={doi}))");
        if(doi!="")db.Database.ExecuteSql($"INSERT INTO Identifier VALUES({Keys.New()},{p.Id},'DOI',{c.Doi},{doi})");
        SetNote(db,p.Id,c.Note);
        Index(db,p.Id,c with {Title=p.Title,Authors=string.Join("; ",names)});
    }

    private static void ValidateProjects(Catalog db,string[] projects)
    {
        if(projects.Any(id=>string.IsNullOrWhiteSpace(id) || db.Project.Find(id)==null))
            throw new WorkbenchException(Failure.TargetChanged);
    }

    public Task EditAsync(Review paper,Citation fields,string[]? projectIds=null)=>RunAsync(db=>
    {
        var p=Check(db,paper);
        if(projectIds!=null)ValidateProjects(db,projectIds);
        SetMetadata(db,p,fields,false);
        if(projectIds!=null)
        {
            var desired=projectIds.ToHashSet(StringComparer.Ordinal);
            var old=db.Database.SqlQuery<string>($"SELECT ProjectId AS Value FROM PaperProject WHERE PaperId={p.Id}").ToArray();
            foreach(var id in old.Where(id=>!desired.Contains(id)))
                db.Database.ExecuteSql($"DELETE FROM PaperProject WHERE PaperId={p.Id} AND ProjectId={id}");
            foreach(var id in desired.Except(old))
                db.Database.ExecuteSql($"INSERT INTO PaperProject VALUES({p.Id},{id},{Keys.Now})");
        }
        db.Database.ExecuteSql($"UPDATE FieldOrigin SET Locked=1,ConfirmedAt={Keys.Now} WHERE PaperId={p.Id}");
        db.LibraryInfo.Single().DataRevision++;
        return true;
    },true);

    public Task<Comparison> CompareAsync(string first,string second)=>RunAsync(db=>
    {
        if(first==second)throw new WorkbenchException(Failure.InvalidInput);
        PaperView Load(string id)=>db.Paper.Find(id) is {DeletedAt:null} p ? View(db,p) : throw new WorkbenchException(Failure.TargetChanged);
        int Count(string id)=>db.Database.SqlQuery<int>($"SELECT count(*) AS Value FROM Source WHERE PaperId={id}").Single();
        return new Comparison(Load(first),Load(second),Count(first),Count(second));
    },false);

    public Task<string[]> RelatedAsync(string id)=>RunAsync(db=>db.Database.SqlQuery<string>($"""
        SELECT CASE WHEN FirstId={id} THEN SecondId ELSE FirstId END AS Value
        FROM PaperRelation WHERE FirstId={id} OR SecondId={id}
        """).ToArray(),false);

    public Task<string> ResolveAsync(string id)=>RunAsync(db=>
        db.Database.SqlQuery<string>($"SELECT SurvivorId AS Value FROM MergeHistory WHERE RetiredId={id}").SingleOrDefault()??id,false);

    private static void Link(Catalog db,string a,string b)
    {
        if(a==b)return;
        if(string.CompareOrdinal(a,b)>0)(a,b)=(b,a);
        db.Database.ExecuteSql($"INSERT OR IGNORE INTO PaperRelation VALUES({a},{b})");
    }

    public Task<string> MergeAsync(MergeDecision decision)=>RunAsync(db=>
    {
        if(Previous(db,decision.OperationId,decision) is string applied)return applied;
        var keep=Check(db,decision.Survivor);
        var lose=Check(db,decision.Other);
        string a=keep.Id,b=lose.Id;
        if(a==b || decision.UseOther.Except(EditableFields).Any())throw new WorkbenchException(Failure.InvalidInput);
        if(decision.LinkOnly)
        {
            Link(db,a,b);
            Touch(db,keep);
            Touch(db,lose);
        }
        else
        {
            var x=View(db,keep).Fields;
            var y=View(db,lose).Fields;
            bool Take(string key)=>decision.UseOther.Contains(key);
            string notes=x.Note.Length==0?y.Note:y.Note.Length==0?x.Note:x.Note+"\n\n"+y.Note;
            var merged=new Citation(Take("Title")?y.Title:x.Title, Take("Authors")?y.Authors:x.Authors,
                Take("Year")?y.Year:x.Year,Take("Doi")?y.Doi:x.Doi,notes,x.Source,Take("Venue")?y.Venue:x.Venue,
                Take("Volume")?y.Volume:x.Volume,Take("Issue")?y.Issue:x.Issue,Take("Pages")?y.Pages:x.Pages,
                Take("Abstract")?y.Abstract:x.Abstract);
            foreach(var field in decision.UseOther)
                db.Database.ExecuteSql($"INSERT OR REPLACE INTO FieldOrigin SELECT {a},FieldName,SourceId,Locked,{Keys.Now} FROM FieldOrigin WHERE PaperId={b} AND FieldName={field}");
            db.Database.ExecuteSql($"DELETE FROM FieldOrigin WHERE PaperId={b}");
            db.Database.ExecuteSql($"UPDATE OR IGNORE PaperProject SET PaperId={a} WHERE PaperId={b}");
            db.Database.ExecuteSql($"DELETE FROM PaperProject WHERE PaperId={b}");
            db.Database.ExecuteSql($"UPDATE Source SET PaperId={a} WHERE PaperId={b}");
            db.Database.ExecuteSql($"UPDATE OR IGNORE Identifier SET PaperId={a} WHERE PaperId={b}");
            db.Database.ExecuteSql($"DELETE FROM Identifier WHERE PaperId={b}");
            db.Database.ExecuteSql($"UPDATE Attachment SET PaperId={a},Revision=Revision+1 WHERE PaperId={b}");
            db.Database.ExecuteSql($"UPDATE Draft SET PaperId={a},BaseRevision=NULL WHERE PaperId={b}");
            if(notes!="")SetNote(db,a,notes);
            db.Database.ExecuteSql($"""
                INSERT OR IGNORE INTO NoteAnnotation(NoteId,AnnotationId,Position)
                SELECT n.Id,r.AnnotationId,r.Position FROM NoteAnnotation r JOIN Note old ON old.Id=r.NoteId
                JOIN Note n ON n.PaperId={a} WHERE old.PaperId={b}
                """);
            keep.DefaultAttachmentId??=lose.DefaultAttachmentId;
            db.Database.ExecuteSql($"DELETE FROM PaperAuthor WHERE PaperId={b}");
            db.Database.ExecuteSql($"DELETE FROM Note WHERE PaperId={b}");
            db.Database.ExecuteSql($"DELETE FROM SearchDocument WHERE PaperId={b}");
            var links=db.Database.SqlQuery<string>($"SELECT CASE WHEN FirstId={b} THEN SecondId ELSE FirstId END AS Value FROM PaperRelation WHERE FirstId={b} OR SecondId={b}").ToArray();
            db.Database.ExecuteSql($"DELETE FROM PaperRelation WHERE FirstId={b} OR SecondId={b}");
            foreach(string other in links)Link(db,a,other);
            SetMetadata(db,keep,merged,true);
            db.Database.ExecuteSql($"UPDATE MergeHistory SET SurvivorId={a} WHERE SurvivorId={b}");
            db.Database.ExecuteSql($"INSERT INTO MergeHistory VALUES({b},{a},{decision.OperationId},{Keys.Now})");
            db.Paper.Remove(lose);
            // TransferJob holds the original target. FinalizeFile must request confirmation for an old ID.
        }
        db.LibraryInfo.Single().DataRevision++;
        Receipt(db,decision.OperationId,"Merge",decision,a);
        return a;
    },true);
}
