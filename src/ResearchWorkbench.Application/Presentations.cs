namespace ResearchWorkbench.Application;

public record PresentationCategoryRef(string Id, string Name);
public record PresentationFileView(string Id, string Title, string OriginalName, string Format,
    long Bytes, string Sha256, string? CategoryId, long CreatedAt, long? LastPlayedAt, int Slides, bool Trashed, long? DeletedAt=null)
{
    public string LastPlayed => LastPlayedAt is long at
        ? DateTimeOffset.FromUnixTimeMilliseconds(at).ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "尚未播放";
}

public interface IPresentationLibrary
{
    Task<PresentationCategoryRef[]> PresentationCategoriesAsync();
    Task<PresentationCategoryRef> CreatePresentationCategoryAsync(string name);
    Task<PresentationFileView[]> PresentationsAsync(bool trash=false);
    Task<PresentationFileView> ImportPresentationAsync(string path, string? categoryId=null, CancellationToken token=default);
    Task EditPresentationAsync(string id, string title, string? categoryId);
    Task TrashPresentationAsync(string id, bool trash);
    Task<int> PurgePresentationAsync(string id, long deletedAt);
    Task CopyPresentationAsync(string id, string destination, CancellationToken token=default);
    Task<string> PresentationPathAsync(string id, CancellationToken token=default);
    Task RememberPresentationAsync(string id, int slides);
}
