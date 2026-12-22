namespace ResearchWorkbench.Domain;

public static class Keys
{
    public static string New() => Guid.NewGuid().ToString("D");
    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}

public enum Failure
{
    LibraryBusy, StorageFull, SchemaTooNew, UpgradeRequired, UnsafePath, IntegrityFailed, FileMissing,
    InvalidPdf, LockedPdf, UnsupportedFormat, LoginPage, RuntimeMissing, TooLarge,
    TargetChanged, RevisionConflict, PolicyDenied, AuthRequired, AccessLimited,
    Offline, TimedOut, RateLimited, Cancelled, Interrupted, InvalidInput, WriteFailed, LibraryModeMismatch
}

public sealed class WorkbenchException(Failure code) : Exception(code.ToString())
{
    public Failure Code { get; } = code;
}
