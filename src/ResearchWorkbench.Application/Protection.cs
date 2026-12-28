namespace ResearchWorkbench.Application;

public record CopyProgress(string Step, int Completed, int Total);
public record BackupSummary(string Directory, string LibraryId, long Revision, DateTimeOffset CreatedAt,
    int Papers, int Trashed, int Attachments, int Files, long Bytes, int Notes, int Positions,int Annotations=0,int Drafts=0,int Presentations=0);
public record RestorePreview(string Directory, BackupSummary Snapshot, string Seal);
public interface ILibraryProtection
{
    Task<BackupSummary> BackupAsync(string parent, IProgress<CopyProgress>? progress=null, CancellationToken token=default);
    Task<BackupSummary> VerifyBackupAsync(string snapshot, IProgress<CopyProgress>? progress=null, CancellationToken token=default);
    Task<RestorePreview> RestoreAsync(string snapshot, string parent, IProgress<CopyProgress>? progress=null, CancellationToken token=default);
    Task<RestorePreview?> PreviousLibraryAsync(CancellationToken token=default);
    Task SelectLibraryAsync(RestorePreview preview, CancellationToken token=default);
}
