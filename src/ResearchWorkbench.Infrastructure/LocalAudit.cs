using ResearchWorkbench.Application;
using ResearchWorkbench.Domain;
using Serilog;
using Serilog.Core;

namespace ResearchWorkbench.Infrastructure;

public sealed class LocalAudit(Locations paths) : IAudit
{
    private readonly Logger logger = new LoggerConfiguration()
        .WriteTo.File(Path.Combine(paths.Home, "Logs", "events-.log"),
            rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7,
            shared: true, outputTemplate: "{Timestamp:O} {Message:lj}{NewLine}")
        .CreateLogger();
    public void Record(EventName action, Failure? failure = null, Site site = Site.Local, Guid? operation = null)
        => logger.Information("{Action} {Code} {Site} {Operation}", action, failure, site, operation);
    public void Dispose() => logger.Dispose();
}
