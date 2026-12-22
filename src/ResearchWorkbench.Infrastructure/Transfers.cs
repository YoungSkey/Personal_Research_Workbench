using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ResearchWorkbench.Application;
using ResearchWorkbench.Domain;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("ResearchWorkbench.Tests")]
namespace ResearchWorkbench.Infrastructure;

public sealed partial class Library
{
    private readonly SemaphoreSlim slots = new(2);
    private readonly SemaphoreSlim commit = new(1);
    internal Action<string>? Checkpoint { get; set; }
    private string StagePath(string id)
    {
        if (!Guid.TryParseExact(id,"D",out _)) throw new WorkbenchException(Failure.UnsafePath);
        return Inside($"staging/{id}.part");
    }
    private static string ObjectPath(string hash) => $"objects/{hash[..2]}/{hash}.pdf";
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static async Task<byte[]> ContentAsync(string path, CancellationToken token)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new WorkbenchException(Failure.FileMissing);
        if (info.Length > FileLimits.Bytes) throw new WorkbenchException(Failure.TooLarge);
        return await File.ReadAllBytesAsync(path,token);
    }
    public async Task<PdfData> ReadAsync(string attachmentId)
    {
        var file = await RunAsync(db => db.FileObject.Find(db.Attachment.Find(attachmentId)?.FileObjectId)
            ?? throw new WorkbenchException(Failure.FileMissing), false).ConfigureAwait(false);
        if (file.Sha256.Length!=64 || file.RelativePath!=ObjectPath(file.Sha256)) throw new WorkbenchException(Failure.UnsafePath);
        var bytes = await ContentAsync(Inside(file.RelativePath),default).ConfigureAwait(false);
        if (Hash(bytes) != file.Sha256)
        {
            await RunAsync(db => db.FileObject.Find(file.Id)!.IntegrityState="Invalid",true);
            throw new WorkbenchException(Failure.IntegrityFailed);
        }
        return new(attachmentId,bytes);
    }
    public DeliverFile Import(string path) => async (staging, token) =>
    {
        if (Path.GetExtension(path).Equals(".caj",StringComparison.OrdinalIgnoreCase)) throw new WorkbenchException(Failure.UnsupportedFormat);
        await using var input = File.OpenRead(path);
        await using var output = new FileStream(staging, FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await FileLimits.CopyAsync(input,output,token);
    };
    public DeliverFile OpenLink(Uri uri, Site site, IApprovedFetch client) => async (staging, token) =>
    {
        await using var output = new FileStream(staging, FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await client.ReceiveAsync(uri,site,output,token);
    };

    private Transfer Status(Catalog db, TransferJob job) => new(job.Id,job.TargetPaperId,job.TargetProjectId,
        job.TargetPaperId != null ? db.Paper.Find(job.TargetPaperId)?.Title ?? "目标已删除" : "待定",
        Enum.Parse<Site>(job.SourceKey),Enum.Parse<Stage>(job.State),job.ErrorCode is null ? null : Enum.Parse<Failure>(job.ErrorCode),
        job.ResultAttachmentId,job.Reused,job.BytesDone);
    public Task<Transfer[]> JobsAsync() => RunAsync(db => db.TransferJob.OrderByDescending(j=>j.UpdatedAt)
        .ToList().Select(j=>Status(db,j)).ToArray(),false);
    public async Task<PdfData> ReadPendingAsync(string jobId,CancellationToken token=default)
    {
        var job=await RunAsync(db=>db.TransferJob.Find(jobId),false,token).ConfigureAwait(false);
        if(job?.State!="Pending")throw new WorkbenchException(Failure.TargetChanged);
        return new(job.Id,await PendingBytesAsync(job,token).ConfigureAwait(false));
    }

    private async Task<byte[]> PendingBytesAsync(TransferJob job,CancellationToken token)
    {
        if(!ValidHash(job.ExpectedHash))throw new WorkbenchException(Failure.IntegrityFailed);
        string stage=StagePath(job.Id);
        string path=File.Exists(stage)?stage:Inside(ObjectPath(job.ExpectedHash!));
        var bytes=await ContentAsync(path,token).ConfigureAwait(false);
        if(Hash(bytes)!=job.ExpectedHash)throw new WorkbenchException(Failure.IntegrityFailed);
        return bytes;
    }
    private Task<Transfer> StateAsync(string id, Stage state, Failure? error = null) => RunAsync(db =>
    {
        var job = db.TransferJob.Find(id)!;
        if (job.State != "Complete")
        {
            job.State=state.ToString();
            job.ErrorCode=error?.ToString();
        }
        return Status(db,job);
    },true);

    public async Task<Transfer> AcceptAsync(Intent intent, DeliverFile receive, InspectPdf check, CancellationToken token)
    {
        var (status, created) = await RunAsync(db =>
        {
            if (Previous(db,intent.OperationId,intent) is string id) return (Status(db,db.TransferJob.Find(id)!),false);
            var job=new TransferJob { OperationId=intent.OperationId, SourceKey=intent.Source.ToString(), ContextId=intent.ContextId,
                TargetPaperId=intent.Target?.PaperId, TargetRevision=intent.Target?.Revision, TargetProjectId=intent.Target==null?intent.ReceivingProjectId:intent.Target.ProjectId,
                RetryOfJobId=intent.RetryOf };
            db.TransferJob.Add(job);
            Receipt(db,intent.OperationId,"Accept",intent,job.Id);
            return (Status(db,job),true);
        },true).ConfigureAwait(false);
        if (!created) return status;
        return await ProcessAsync(status.Id,receive,check,false,token);
    }

    public async Task<Transfer> ConfirmAsync(string operationId,string jobId,Target target,InspectPdf check,CancellationToken token)
    {
        var previous = await RunAsync(db =>
        {
            var input = new { jobId,target };
            var job=db.TransferJob.Find(jobId) ?? throw new WorkbenchException(Failure.TargetChanged);
            if (Previous(db,operationId,input)!=null) return Status(db,job);
            if (job.State!="Pending") throw new WorkbenchException(Failure.RevisionConflict);
            job.TargetPaperId=target.PaperId;
            job.TargetProjectId=target.ProjectId;
            job.TargetRevision=target.Revision;
            job.State="Validating";
            job.ErrorCode=null;
            Receipt(db,operationId,"Confirm",input,jobId);
            return null;
        },true).ConfigureAwait(false);
        return previous ?? await ProcessAsync(jobId,null,check,true,token);
    }

    // Only the generated stage of a durable terminal job may be removed.
    // Pending/committing files can still be needed for confirmation or replay.
    private void CleanStage(string jobId)
    {
        var path=StagePath(jobId);
        if(File.Exists(path)) File.Delete(path);
    }

    private async Task<Transfer> EndAsync(string id,Stage state,Failure failure)
    {
        var terminal=await StateAsync(id,state,failure);
        if(terminal.State is Stage.Failed or Stage.Cancelled or Stage.Complete) CleanStage(id);
        return terminal;
    }

    private async Task<Transfer> ProcessAsync(string id, DeliverFile? receive, InspectPdf check, bool confirmed, CancellationToken token)
    {
        try
        {
            await slots.WaitAsync(token);
            try
            {
                string stage = StagePath(id);
                if (receive != null)
                {
                    await StateAsync(id,Stage.Receiving);
                    await receive(stage,token);
                    Checkpoint?.Invoke("staged");
                    await StateAsync(id,Stage.Validating);
                }
                var job = await RunAsync(db=>db.TransferJob.Find(id)!,false);
                string? known = job.ExpectedHash;
                if(known!=null && !ValidHash(known))throw new WorkbenchException(Failure.IntegrityFailed);
                string path = File.Exists(stage) || known == null ? stage : Inside(ObjectPath(known));
                byte[] bytes = await ContentAsync(path,token);
                string header = Encoding.ASCII.GetString(bytes,0,Math.Min(bytes.Length,512)).TrimStart().ToLowerInvariant();
                if (header.StartsWith("<") || header.Contains("<html")) throw new WorkbenchException(Failure.LoginPage);
                if (header.StartsWith("caj")) throw new WorkbenchException(Failure.UnsupportedFormat);
                if (!header.StartsWith("%pdf-") || !Encoding.ASCII.GetString(bytes,Math.Max(0,bytes.Length-1024),Math.Min(bytes.Length,1024)).Contains("%%EOF"))
                    throw new WorkbenchException(Failure.InvalidPdf);
                string hash=Hash(bytes);
                if (known != null && known!=hash) throw new WorkbenchException(Failure.IntegrityFailed);
                var pdf = await check(new(id,bytes),token);
                if (pdf.Pages<1) throw new WorkbenchException(Failure.InvalidPdf);
                await RunAsync(db =>
                {
                    var current=db.TransferJob.Find(id)!;
                    current.ExpectedHash=hash;
                    current.BytesDone=bytes.Length;
                    return current.Id;
                },true);
                Checkpoint?.Invoke("validated");
                await commit.WaitAsync(token);
                try
                {
                    token.ThrowIfCancellationRequested();
                    bool valid = await RunAsync(db => Matches(db,job,confirmed ? "" : pdf.Title),false);
                    if (!valid) return await StateAsync(id,Stage.Pending,Failure.TargetChanged);
                    await StateAsync(id,Stage.Committing);
                    string relative=ObjectPath(hash), destination=Inside(relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    bool reused=File.Exists(destination);
                    if (!reused) File.Move(stage,destination,false);
                    if (Hash(await ContentAsync(destination,default))!=hash) throw new WorkbenchException(Failure.IntegrityFailed);
                    Checkpoint?.Invoke("moved");
                    var result=await RunAsync(db=>FinalizeFile(db,id,hash,relative,pdf.Pages,reused),true);
                    Checkpoint?.Invoke("committed");
                    if (result.State==Stage.Complete) CleanStage(id);
                    return result;
                }
                finally { commit.Release(); }
            }
            finally { slots.Release(); }
        }
        catch (OperationCanceledException) { return await EndAsync(id,Stage.Cancelled,Failure.Cancelled); }
        catch (Exception ex) when (ex is WorkbenchException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            var why = ex switch
            {
                WorkbenchException error => error.Code,
                TimeoutException => Failure.TimedOut,
                IOException io when (io.HResult & 0xffff) is 112 or 39 => Failure.StorageFull,
                _ => Failure.WriteFailed
            };
            return await EndAsync(id,Stage.Failed,why);
        }
    }

    private static bool Matches(Catalog db, TransferJob job,string title)
    {
        if (job.TargetPaperId is null || db.Paper.Find(job.TargetPaperId) is not { DeletedAt: null } p ||
            p.Revision != job.TargetRevision) return false;
        if (job.TargetProjectId!=null && !db.Database.SqlQuery<int>($"SELECT 1 AS Value FROM PaperProject WHERE PaperId={p.Id} AND ProjectId={job.TargetProjectId}").Any()) return false;
        return string.IsNullOrWhiteSpace(title) || Terms.Key(title)==p.TitleKey;
    }
    private Transfer FinalizeFile(Catalog db,string id,string hash,string relative,int pages,bool reused)
    {
        var job=db.TransferJob.Find(id)!;
        if (job.State=="Complete") return Status(db,job);
        if (!Matches(db,job,""))
        {
            job.State="Pending";
            job.ErrorCode="TargetChanged";
            return Status(db,job);
        }
        var paper=db.Paper.Find(job.TargetPaperId)!;
        var file=db.FileObject.SingleOrDefault(f=>f.Sha256==hash);
        if (file==null)
        {
            file=new FileObject { RelativePath=relative,Sha256=hash,ByteLength=job.BytesDone };
            db.FileObject.Add(file);
            db.SaveChanges();
        }
        else if (file.ByteLength!=job.BytesDone || file.RelativePath!=relative) throw new WorkbenchException(Failure.IntegrityFailed);
        file.IntegrityState="Ok";
        file.CheckedAt=Keys.Now;
        var attachment=db.Attachment.Where(a=>a.PaperId==paper.Id && a.FileObjectId==file.Id).OrderByDescending(a=>a.Role=="Main").FirstOrDefault();
        if (attachment==null)
        {
            string source=Keys.New();
            db.Database.ExecuteSql($"INSERT INTO Source VALUES({source},{paper.Id},{job.SourceKey},'File',{Keys.Now})");
            attachment=new Attachment { PaperId=paper.Id,FileObjectId=file.Id,PageCount=pages,SourceId=source };
            db.Attachment.Add(attachment);
            db.SaveChanges();
            paper.DefaultAttachmentId ??= attachment.Id;
            db.Entry(paper).Property(p=>p.UpdatedAt).IsModified=true;
        }
        job.ResultAttachmentId=attachment.Id;
        job.State="Complete";
        job.Reused=reused;
        job.ErrorCode=null;
        db.LibraryInfo.Single().DataRevision++;
        Receipt(db,id,"Attach",new { id,hash },attachment.Id);
        return Status(db,job);
    }

    private static bool ValidHash(string? hash)=>hash is {Length:64} &&
        hash.All(c=>char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    private async Task VerifyPendingAsync(TransferJob job,CancellationToken token)
    {
        // A pending job still requires a human choice. Only verify its local bytes.
        try
        {
            await PendingBytesAsync(job,token);
            if(job.ErrorCode==nameof(Failure.WriteFailed))await StateAsync(job.Id,Stage.Pending,Failure.TargetChanged);
        }
        catch(WorkbenchException error)
        {
            await EndAsync(job.Id,Stage.Failed,error.Code);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            // A temporary sharing violation must not discard the file or prevent startup.
            await StateAsync(job.Id,Stage.Pending,Failure.WriteFailed);
        }
    }

    public async Task RecoverAsync(InspectPdf check,CancellationToken token)
    {
        foreach (var job in await RunAsync(db=>db.TransferJob.AsNoTracking().ToArray(),false,token))
        {
            token.ThrowIfCancellationRequested();
            if (job.State is "Complete" or "Cancelled" or "Failed") CleanStage(job.Id);
            if (job.State=="Pending")await VerifyPendingAsync(job,token);
            if (job.State is "Queued" or "Receiving" or "Validating" or "Committing")
            {
                if (job.ExpectedHash==null) await EndAsync(job.Id,Stage.Failed,Failure.Interrupted);
                else await ProcessAsync(job.Id,null,check,false,token);
            }
        }
    }
}
