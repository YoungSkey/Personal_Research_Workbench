using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Application;

public record ProjectRef(string Id, string Name, string? ParentId=null, int Revision=1)
{
    public string Path { get; init; } = Name;
    public string Description { get; init; } = "";
    public string Color { get; init; } = "#527CA8";
}
public record VersionView(string Id,string Label,string Role,bool Default,bool Available,int Pages,long Bytes,
    int References,Position? Last,string Fingerprint);
public record Review(string Id,int Revision);
public record Comparison(PaperView First,PaperView Second,int FirstSources,int SecondSources);
public record MergeDecision(string OperationId,Review Survivor,Review Other,string[] UseOther,bool LinkOnly=false);
public record RemovalPlan(Review Paper,int Files,int Shared,long Reclaimable,bool HasNotes,string Token);
public record ParsedEntry(Citation? Fields,string Error="");
public record Citation(string Title, string Authors = "", int? Year = null, string Doi = "", string Note = "",
    Site Source = Site.Local, string Venue = "",string Volume="",string Issue="",string Pages="",string Abstract="");
public record Position(int Page = 1, double Scale = 1, double X = 0, double Y = 0,int Rotation=0);
public record PaperView(string Id, int Revision, Citation Fields, string? AttachmentId, string[] Projects, Position? Last)
{
    public Review Review => new(Id,Revision);
    public string Title => Fields.Title;
    public int Pages { get; init; }
    public long Bytes { get; init; }
    public string ReadingState { get; init; } = "Unread";
    public long? LastRead { get; init; }
    public long? Deleted { get; init; }
    public int AttachmentCount { get; init; }
    public string Extracts {get;init;}="";
    public string Identifiers {get;init;}="";
    public string HitField {get;init;}="";
    public string Status => AttachmentId == null ? "已收藏 · 待补全文" : "已收藏 · 本地可读";
}
public record SaveCommand(string OperationId, Citation Fields, string? ProjectId, string? ReuseId = null,
    int? ExpectedRevision = null, bool KeepSeparate = false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string[]? ProjectIds=null);
public record Saved(string? PaperId, PaperView? Duplicate = null);
public record Lookup(string ContextId, string? ProjectId, PaperView? Original, Position Position);
public record Target(string PaperId, int Revision, string? ProjectId);
public enum Stage { Queued, Receiving, Validating, Pending, Committing, Complete, Failed, Cancelled }
public record Transfer(string Id, string? PaperId, string? ProjectId, string Title, Site Source, Stage State,
    Failure? Error, string? AttachmentId, bool Reused, long Bytes);
public record Intent(string OperationId, Target? Target, Site Source, string? ContextId = null, string? RetryOf = null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? ReceivingProjectId=null);
public record PdfData(string AttachmentId, byte[] Bytes);
public record PdfCheck(int Pages, string Title);
public delegate Task<PdfCheck> InspectPdf(PdfData data, CancellationToken token);
public delegate Task DeliverFile(string stagingPath, CancellationToken token);
public interface IWorkspace : ILibrary, ILibraryProtection, IReading, IPresentationLibrary
{
    Task<ProjectRef[]> ProjectsAsync();
    Task<ProjectRef> CreateProjectAsync(string name,string? parentId=null,string description="",string color="#527CA8");
    Task ChangeProjectAsync(ProjectRef project,string name,string? parentId,bool delete=false,string? description=null,string? color=null);
    Task OrganizeAsync(Review[] papers,string? projectId,bool remove,string? tag=null);
    Task MovePapersAsync(Review[] papers,ProjectRef? source,ProjectRef target);
    Task<int> SyncFoldersAsync(CancellationToken token=default);
    Task<RestorePreview> CopyLibraryAsync(string parent,IProgress<CopyProgress>? progress=null,CancellationToken token=default);
    Task EditAsync(Review paper,Citation fields,string[]? projectIds=null);
    Task<Comparison> CompareAsync(string first,string second);
    Task<string> MergeAsync(MergeDecision decision);
    Task<string[]> RelatedAsync(string id);
    Task<string> ResolveAsync(string id);
    Task<VersionView[]> VersionsAsync(string id);
    Task SetVersionAsync(Review paper,string attachmentId,string label,string role,bool makeDefault);
    Task RestoreFileAsync(Review paper,string attachmentId,string path,CancellationToken token);
    Task<RemovalPlan> PlanRemovalAsync(Review paper);
    Task<int> PurgeAsync(RemovalPlan plan);
    Task<int> CleanupAsync();
    ParsedEntry[] ParseEntries(string text,Site source);
    Task<PaperView[]> ListAsync(bool trash, CancellationToken token = default);
    Task UpdateReadingAsync(string id, string originalNote, string note, string state);
    Task TrashPapersAsync(Review[] papers);
    Task SavePdfCopyAsync(string jobId,string destination,CancellationToken token=default);
    Task SetTrashedAsync(string id, int revision, bool deleted);
    Task<PaperView[]> SearchAsync(string term, string? projectId = null, CancellationToken token = default);
    Task<PaperView?> GetAsync(string id);
    Task<Saved> SaveAsync(SaveCommand command);
    Task<PdfData> ReadAsync(string attachmentId);
    Task RememberAsync(string attachmentId, Position position);
    Task<Transfer[]> JobsAsync();
    Task<Transfer[]> TaskCenterJobsAsync();
    Task<int> ClearTaskHistoryAsync(string? jobId=null);
    Task<PdfData> ReadPendingAsync(string jobId,CancellationToken token=default);
    Task<Transfer> AcceptAsync(Intent intent, DeliverFile receive, InspectPdf check, CancellationToken token);
    Task<Transfer> ConfirmAsync(string operationId, string jobId, Target target, InspectPdf check, CancellationToken token);
    Task RecoverAsync(InspectPdf check, CancellationToken token);
    DeliverFile Import(string path);
    DeliverFile OpenLink(Uri uri, Site site, IApprovedFetch client);
    Citation ParseCitation(string text, Site source);
}
