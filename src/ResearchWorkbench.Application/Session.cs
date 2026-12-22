using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Application;

public record Locations(string Home, string Library, bool Sample)
{
    public static Locations ForUser(string data, bool sample)
    {
        string home = Path.Combine(data, sample ? "Sample" : "Personal");
        return new(home, Path.Combine(home, "Library"), sample);
    }
    public string Profile(string name) => Path.Combine(Home, "Browser", name);
}

public enum EventName { Started, Closed, Migration, RuntimeMissing, Blocked, Saved, Error }
public enum Site { Local, Scholar, Cnki, Fixture, OpenPdf, OpenAlex, Crossref, Web }
public interface IAudit : IDisposable
{
    void Record(EventName action, Failure? failure = null, Site site = Site.Local, Guid? operation = null);
}

public interface ILibrary : IDisposable
{
    string LibraryId { get; }
    Locations Paths { get; }
}
