using Microsoft.EntityFrameworkCore;
using ResearchWorkbench.Application;
using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Infrastructure;

public sealed partial class Library
{
    private VersionView[] Versions(Catalog db,Paper paper)
    {
        return db.Attachment.Where(x=>x.PaperId==paper.Id).OrderByDescending(x=>x.Id==paper.DefaultAttachmentId)
            .ThenBy(x=>x.CreatedAt).ToArray().Select(a=>
        {
            var file=db.FileObject.Find(a.FileObjectId)!;
            var last=db.Database.SqlQuery<Position>($"SELECT PageNo AS Page,Scale,OffsetX AS X,OffsetY AS Y,Rotation FROM ReadingPosition WHERE AttachmentId={a.Id}")
                .AsEnumerable().SingleOrDefault();
            var info=new FileInfo(Inside(file.RelativePath));
            return new VersionView(a.Id,a.VersionLabel,a.Role,a.Id==paper.DefaultAttachmentId,
                file.IntegrityState=="Ok" && info.Exists && info.Length==file.ByteLength,
                a.PageCount,file.ByteLength,db.Attachment.Count(x=>x.FileObjectId==file.Id),last,file.Sha256);
        }).ToArray();
    }

    public Task<VersionView[]> VersionsAsync(string id)=>RunAsync(db=>
        Versions(db,db.Paper.Find(id)??throw new WorkbenchException(Failure.TargetChanged)),false);

    public Task SetVersionAsync(Review paper,string attachmentId,string label,string role,bool makeDefault)=>RunAsync(db=>
    {
        var p=Check(db,paper);
        var file=db.Attachment.Find(attachmentId);
        if(file==null || file.PaperId!=p.Id)throw new WorkbenchException(Failure.TargetChanged);
        if(label is not ("Unknown" or "Preprint" or "Accepted" or "Published") ||
            role is not ("Main" or "Supplement") || (makeDefault && role!="Main"))
            throw new WorkbenchException(Failure.InvalidInput);
        if(makeDefault && !Versions(db,p).Single(x=>x.Id==attachmentId).Available)
            throw new WorkbenchException(Failure.FileMissing);
        file.VersionLabel=label;
        file.Role=role;
        db.SaveChanges();
        if(role!="Main" && p.DefaultAttachmentId==attachmentId)
            p.DefaultAttachmentId=db.Attachment.Where(x=>x.PaperId==p.Id && x.Role=="Main").OrderBy(x=>x.CreatedAt).Select(x=>x.Id).FirstOrDefault();
        if(role=="Main" && (makeDefault || p.DefaultAttachmentId==null))p.DefaultAttachmentId=file.Id;
        Touch(db,p);
        db.LibraryInfo.Single().DataRevision++;
        return true;
    },true);

    public async Task RestoreFileAsync(Review paper,string attachmentId,string path,CancellationToken token)
    {
        var bytes=await ContentAsync(path,token).ConfigureAwait(false);
        var hash=Hash(bytes);
        await commit.WaitAsync(token);
        try
        {
            await RunAsync(db=>
            {
                var p=Check(db,paper);
                var a=db.Attachment.Find(attachmentId);
                if(a?.PaperId!=p.Id)throw new WorkbenchException(Failure.TargetChanged);
                var f=db.FileObject.Find(a.FileObjectId)!;
                if(f.Sha256!=hash || bytes.Length!=f.ByteLength || f.RelativePath!=ObjectPath(hash))
                    throw new WorkbenchException(Failure.IntegrityFailed);
                string target=Inside(f.RelativePath);
                if(!File.Exists(target))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    string temp=StagePath(Keys.New());
                    try
                    {
                        using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))output.Write(bytes);
                        token.ThrowIfCancellationRequested();
                        File.Move(temp,target,false);
                    }
                    finally {if(File.Exists(temp))File.Delete(temp);}
                }
                else if(Hash(File.ReadAllBytes(target))!=hash)throw new WorkbenchException(Failure.IntegrityFailed);
                f.CheckedAt=Keys.Now;
                f.IntegrityState="Ok";
                Touch(db,p);
                db.LibraryInfo.Single().DataRevision++;
                return true;
            },true,token);
        }
        finally {commit.Release();}
    }

    private static bool InUse(Catalog db,string hash)=>db.TransferJob.Any(j=>j.ExpectedHash==hash &&
        j.State!="Complete" && j.State!="Cancelled" && j.State!="Failed");

    private RemovalPlan Removal(Catalog db,Review review)
    {
        var p=Check(db,review,true);
        var objects=db.Attachment.Where(x=>x.PaperId==p.Id).Select(x=>x.FileObjectId).Distinct().ToArray();
        int shared=0;
        long bytes=0;
        foreach(var id in objects)
        {
            var f=db.FileObject.Find(id)!;
            if(db.Attachment.Any(x=>x.FileObjectId==id && x.PaperId!=p.Id) || InUse(db,f.Sha256))shared++;
            else if(File.Exists(Inside(f.RelativePath)))bytes+=f.ByteLength;
        }
        bool notes=db.Database.SqlQuery<int>($"SELECT 1 AS Value FROM Note WHERE PaperId={p.Id} AND length(Body)>0").Any() ||
            db.Database.SqlQuery<int>($"SELECT 1 AS Value FROM Annotation m JOIN Attachment a ON a.Id=m.AttachmentId WHERE a.PaperId={p.Id}").Any() ||
            db.Database.SqlQuery<int>($"SELECT 1 AS Value FROM Draft WHERE PaperId={p.Id}").Any();
        return new(review,objects.Length,shared,bytes,notes,Digest(new{review,objects,shared,bytes,notes}));
    }
    public Task<RemovalPlan> PlanRemovalAsync(Review paper)=>RunAsync(db=>Removal(db,paper),false);

    public async Task<int> PurgeAsync(RemovalPlan plan)
    {
        await commit.WaitAsync();
        try
        {
            await RunAsync(db=>
            {
                if(Removal(db,plan.Paper)!=plan)throw new WorkbenchException(Failure.RevisionConflict);
                var p=Check(db,plan.Paper,true);
                string id=p.Id;
                if(db.TransferJob.Any(j=>j.TargetPaperId==id && j.State!="Complete" && j.State!="Cancelled" && j.State!="Failed"))
                    throw new WorkbenchException(Failure.LibraryBusy);
                var objects=db.Attachment.Where(a=>a.PaperId==id).Select(a=>a.FileObjectId).Distinct().ToArray();
                p.DefaultAttachmentId=null;
                db.SaveChanges();
                db.Database.ExecuteSql($"UPDATE TransferJob SET ResultAttachmentId=NULL WHERE ResultAttachmentId IN (SELECT Id FROM Attachment WHERE PaperId={id})");
                db.Database.ExecuteSql($"DELETE FROM ReadingPosition WHERE AttachmentId IN (SELECT Id FROM Attachment WHERE PaperId={id})");
                db.Database.ExecuteSql($"DELETE FROM Attachment WHERE PaperId={id}");
                db.Database.ExecuteSql($"DELETE FROM FieldOrigin WHERE PaperId={id}");
                db.Database.ExecuteSql($"DELETE FROM Source WHERE PaperId={id}");
                db.Database.ExecuteSql($"DELETE FROM PaperAuthor WHERE PaperId={id}");
                db.Database.ExecuteSql($"DELETE FROM Identifier WHERE PaperId={id}");
                db.Database.ExecuteSql($"DELETE FROM Note WHERE PaperId={id}");
                db.Database.ExecuteSql($"DELETE FROM PaperProject WHERE PaperId={id}");
                db.Database.ExecuteSql($"DELETE FROM PaperRelation WHERE FirstId={id} OR SecondId={id}");
                db.Database.ExecuteSql($"DELETE FROM MergeHistory WHERE SurvivorId={id}");
                db.Paper.Remove(p);
                foreach(string obj in objects)
                    if(!db.Attachment.Any(a=>a.FileObjectId==obj))
                        db.Database.ExecuteSql($"INSERT OR IGNORE INTO Cleanup VALUES({obj})");
                db.LibraryInfo.Single().DataRevision++;
                return true;
            },true);
        }
        finally {commit.Release();}
        return await CleanupAsync();
    }

    public async Task<int> CleanupAsync()
    {
        await commit.WaitAsync();
        try
        {
            return await RunAsync(db=>
            {
                int pending=0;
                foreach(var id in db.Database.SqlQueryRaw<string>("SELECT FileObjectId AS Value FROM Cleanup").ToArray())
                {
                    var file=db.FileObject.Find(id)!;
                    if(db.Attachment.Any(a=>a.FileObjectId==id))
                    {
                        db.Database.ExecuteSql($"DELETE FROM Cleanup WHERE FileObjectId={id}");
                        continue;
                    }
                    if(InUse(db,file.Sha256) || file.Sha256.Length!=64 || file.RelativePath!=ObjectPath(file.Sha256))
                    {pending++; continue;}
                    try
                    {
                        string path=Inside(file.RelativePath);
                        if(File.Exists(path))
                        {
                            if(new FileInfo(path).Length!=file.ByteLength || Hash(File.ReadAllBytes(path))!=file.Sha256)
                            {pending++;continue;}
                            File.Delete(path);
                        }
                    }
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or WorkbenchException)
                    {pending++;continue;}
                    db.Database.ExecuteSql($"DELETE FROM Cleanup WHERE FileObjectId={id}");
                    db.FileObject.Remove(file);
                }
                return pending+RecoverPresentationPurges(db);
            },true);
        }
        finally{commit.Release();}
    }
}
