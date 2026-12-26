using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ResearchWorkbench.Application;
using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Infrastructure;

public sealed partial class Library
{
    private static string Digest(object value) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    private static string? Previous(Catalog db, string id, object input)
    {
        if (!Guid.TryParseExact(id, "D", out _)) throw new WorkbenchException(Failure.InvalidInput);
        var receipt = db.WriteReceipt.Find(id);
        if (receipt == null) return null;
        if (receipt.InputDigest != Digest(input)) throw new WorkbenchException(Failure.RevisionConflict);
        return receipt.ResultRef;
    }
    private static void Receipt(Catalog db, string id, string action, object input, string result)
    {
        db.WriteReceipt.Add(new() { OperationId = id, Action = action, InputDigest = Digest(input), ResultRef = result });
    }

    public Task<ProjectRef[]> ProjectsAsync() => RunAsync(db =>
    {
        var items=db.Project.ToDictionary(x=>x.Id);
        return items.Values.Select(p=>
        {
            string path=p.Name;
            var seen=new HashSet<string>{p.Id};
            for(var parent=p.ParentId;parent!=null;parent=items[parent].ParentId)
            {
                if(!seen.Add(parent)) throw new WorkbenchException(Failure.IntegrityFailed);
                path=items[parent].Name+" / "+path;
            }
            return new ProjectRef(p.Id,p.Name,p.ParentId,p.Revision){Path=path,Description=p.Description,Color=p.Color};
        }).OrderBy(p=>p.Path).ToArray();
    },false);

    private sealed class Detail
    {
        public string Authors { get; set; } = "";
        public string Identifiers { get; set; } = "";
        public string Notes { get; set; } = "";
        public string Provider { get; set; } = "";
        public string Projects { get; set; } = "";
    }

    private PaperView View(Catalog db, Paper paper)
    {
        var d = db.Database.SqlQuery<Detail>($"""
            SELECT Authors, Identifiers, Notes,
            (SELECT Provider FROM Source WHERE PaperId={paper.Id} AND Role='Discovery' LIMIT 1) AS Provider,
            coalesce((SELECT group_concat(ProjectId) FROM PaperProject WHERE PaperId={paper.Id}),'') AS Projects
            FROM SearchDocument WHERE PaperId={paper.Id}
            """).Single();
        string? attachment = null;
        int pages=0;
        long bytes=0;
        foreach (var a in db.Attachment.Where(a => a.PaperId == paper.Id && a.Role == "Main" && a.PageCount > 0)
                     .OrderByDescending(a => a.Id == paper.DefaultAttachmentId).ToList())
        {
            var file = db.FileObject.Find(a.FileObjectId)!;
            var info = new FileInfo(Inside(file.RelativePath));
            if (file.IntegrityState == "Ok" && info.Exists && info.Length == file.ByteLength)
            { attachment = a.Id; pages=a.PageCount; bytes=file.ByteLength; break; }
        }
        var pos = attachment == null ? null : db.Database.SqlQuery<Position>($"""
            SELECT PageNo AS Page, Scale, OffsetX AS X, OffsetY AS Y,Rotation FROM ReadingPosition
            WHERE AttachmentId={attachment}
            """).AsEnumerable().SingleOrDefault();
        return new(paper.Id, paper.Revision, new(paper.Title, d.Authors, paper.Year, d.Identifiers, d.Notes,
            Enum.Parse<Site>(d.Provider), paper.Venue,paper.Volume,paper.Issue,paper.Pages,paper.Abstract), attachment, d.Projects.Split(',',StringSplitOptions.RemoveEmptyEntries),pos)
            { Pages=pages, Bytes=bytes, ReadingState=paper.ReadingState,AttachmentCount=db.Attachment.Count(a=>a.PaperId==paper.Id) };
    }

    public Task<PaperView?> GetAsync(string id) => RunAsync(db => db.Paper.Find(id) is { DeletedAt: null } p ? View(db,p) : null, false);
    public Task<PaperView[]> SearchAsync(string term, string? projectId = null, CancellationToken token = default)
    {
        string key = Terms.Key(term), doi = Terms.Doi(term);
        return RunAsync(db =>
        {
            string phrase = "\"" + key.Replace("\"","\"\"") + "\"";
            var ids = db.Database.SqlQuery<string>($"""
                SELECT p.Id AS Value FROM Paper p JOIN IndexedDocument s ON p.Id=s.PaperId
                WHERE p.DeletedAt IS NULL AND ({projectId} IS NULL OR EXISTS
                 (SELECT 1 FROM PaperProject WHERE PaperId=p.Id AND ProjectId={projectId}))
                AND ({key}='' OR instr(p.TitleKey,{key})>0 OR ({doi}<>'' AND EXISTS(SELECT 1 FROM Identifier WHERE PaperId=p.Id AND NormalizedValue={doi}))
                OR instr(lower(s.Authors),{key})>0 OR instr(lower(s.Notes),{key})>0
                OR instr(lower(p.Venue),{key})>0 OR instr(lower(p.Abstract),{key})>0 OR instr(lower(s.Identifiers),{key})>0
                OR (length({key})>=3 AND s.RowKey IN (SELECT rowid FROM SearchFts WHERE SearchFts MATCH {phrase})))
                ORDER BY (s.Identifiers={doi} AND {doi}<>'') DESC,(p.TitleKey={key}) DESC,p.UpdatedAt DESC,p.Id LIMIT 50
                """).ToArray();
            return ids.Select(id => {
                token.ThrowIfCancellationRequested();
                var paper=View(db,db.Paper.Find(id)!);
                return paper with {HitField=LocalMatch.Field(paper,term,doi)??"摘录"};
            }).ToArray();
        }, false, token);
    }

    public Task<Saved> SaveAsync(SaveCommand command) => RunAsync(db =>
    {
        if (Previous(db, command.OperationId, command) is string existing) return new Saved(existing);
        var projects=(command.ProjectIds??[]).Concat(command.ProjectId is {} primary?[primary]:Array.Empty<string>()).Distinct(StringComparer.Ordinal).ToArray();
        ValidateProjects(db,projects);
        var c = command.Fields;
        string title = c.Title.Trim().Trim('"','“','”'), key = Terms.Key(title), doi = Terms.Doi(c.Doi);
        if (!Terms.CanSearch(title) || c.Year is < 1000 or > 9999 || c.Note.Length > 64002 ||
            (doi != "" && !Regex.IsMatch(doi,@"^10\.[0-9]{4,9}/[^?#\s]+$"))) throw new WorkbenchException(Failure.InvalidInput);
        Paper paper;
        if (command.ReuseId is string id)
        {
            paper = db.Paper.Find(id) ?? throw new WorkbenchException(Failure.TargetChanged);
            if (paper.DeletedAt != null || paper.Revision != command.ExpectedRevision) throw new WorkbenchException(Failure.RevisionConflict);
        }
        else
        {
            if (!command.KeepSeparate)
            {
                var match = db.Database.SqlQuery<string>($"""
                    SELECT p.Id AS Value FROM Paper p JOIN SearchDocument s ON s.PaperId=p.Id WHERE p.DeletedAt IS NULL
                    AND (({doi}<>'' AND EXISTS(SELECT 1 FROM Identifier WHERE PaperId=p.Id AND NormalizedValue={doi})) OR p.TitleKey={key} OR
                    (length({key})>=8 AND length(p.TitleKey)>=8 AND (instr(p.TitleKey,{key})>0 OR instr({key},p.TitleKey)>0)))
                    ORDER BY (s.Identifiers={doi} AND {doi}<>'') DESC,(p.TitleKey={key}) DESC, (p.Year={c.Year}) DESC,(s.Authors={c.Authors}) DESC,p.Id LIMIT 1
                    """).AsEnumerable().FirstOrDefault();
                if (match != null) return new Saved(null,View(db,db.Paper.Find(match)!));
            }
            paper = new Paper { Title = title, TitleKey = key, Year = c.Year, Venue = c.Venue.Trim(),
                Volume=c.Volume,Issue=c.Issue,Pages=c.Pages,Abstract=c.Abstract };
            db.Paper.Add(paper);
            db.SaveChanges();
            long now = Keys.Now;
            string source = Keys.New();
            db.Database.ExecuteSql($"INSERT INTO Source VALUES({source},{paper.Id},{c.Source.ToString()},'Discovery',{now})");
            var names = c.Authors.Split([';','；'],StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            for (int n=0; n<names.Length; n++)
                db.Database.ExecuteSql($"INSERT INTO PaperAuthor VALUES({paper.Id},{n},{names[n]})");
            if (doi != "") db.Database.ExecuteSql($"INSERT INTO Identifier VALUES({Keys.New()},{paper.Id},'DOI',{c.Doi},{doi})");
            if (c.Note != "") db.Database.ExecuteSql($"INSERT INTO Note VALUES({Keys.New()},{now},{now},1,{paper.Id},{c.Note})");
            foreach (var field in new[] { "Title","Authors","Year","Venue","Doi","Volume","Issue","Pages","Abstract" })
                db.Database.ExecuteSql($"INSERT INTO FieldOrigin VALUES({paper.Id},{field},{source},1,{now})");
            db.Database.ExecuteSql($"INSERT INTO SearchDocument(PaperId,Title,Authors,Identifiers,Notes) VALUES({paper.Id},{title},{string.Join("; ",names)},{doi},{c.Note})");
        }
        foreach(var project in projects)
            if(db.Database.ExecuteSql($"INSERT OR IGNORE INTO PaperProject VALUES({paper.Id},{project},{Keys.Now})")>0 && command.ReuseId!=null)
                Touch(db,paper);
        db.LibraryInfo.Single().DataRevision++;
        Receipt(db,command.OperationId,"Collect",command,paper.Id);
        return new Saved(paper.Id);
    },true);

    public Task RememberAsync(string attachmentId, Position p) => RunAsync(db =>
    {
        if (!(p.Page >= 1 && p.Page <= db.Attachment.Find(attachmentId)?.PageCount && p.X is >=0 and <=1 &&
            p.Y is >=0 and <=1 && p.Scale is >=0.25 and <=4 && p.Rotation is 0 or 90 or 180 or 270)) throw new WorkbenchException(Failure.InvalidInput);
        db.LibraryInfo.Single().DataRevision++;
        return db.Database.ExecuteSql($"INSERT OR REPLACE INTO ReadingPosition VALUES({attachmentId},{p.Page},{p.Scale},{p.X},{p.Y},{Keys.Now},{p.Rotation})");
    },true);

}
