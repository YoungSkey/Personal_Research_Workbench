using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using ResearchWorkbench.Application;
using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Infrastructure;

public static class PolicyLoader
{
    private record Manifest(int Version, Rule[] Rules, bool WebBrowsing=false);
    public static AccessPolicy Load(string file, bool sample)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(file), options);
        if (manifest is not { Version: 2, Rules: not null }) throw new WorkbenchException(Failure.PolicyDenied);
        List<Rule> rules = [..manifest.Rules.Where(r => r.Site is Site.Cnki or Site.Scholar or Site.OpenPdf)];
        if (sample)
        {
            var until = DateTimeOffset.MaxValue;
            rules.Add(new(Site.Fixture, Purpose.Page, "sample.invalid", "/", "Document", "Side", until));
            rules.Add(new(Site.Fixture, Purpose.Preview, "sample.invalid", "/preview", "Document", "Side", until));
            rules.Add(new(Site.Fixture, Purpose.Download, "sample.invalid", "/download", "Document", "Side", until));
            rules.Add(new(Site.Fixture, Purpose.OpenFile, "sample.invalid", "/open", "Pdf", "Client", until));
        }
        return new AccessPolicy(rules,manifest.WebBrowsing);
    }
}

public sealed class ApprovedFetch : IApprovedFetch, IDisposable
{
    private readonly HttpClient client;
    private readonly AccessPolicy policy;
    private readonly HttpClient? fixture;
    public ApprovedFetch(AccessPolicy policy, HttpMessageHandler? substitute = null,HttpMessageHandler? publicTransport=null)
    {
        this.policy = policy;
        fixture = substitute==null?null:new HttpClient(substitute);
        client = new HttpClient(publicTransport ?? new HttpClientHandler
            { AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false });
    }

    public async Task ReceiveAsync(Uri uri, Site site, Stream output, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            for (int redirect = 0; redirect <= 4; redirect++)
            {
                var receiver=site switch { Site.Fixture=>fixture, Site.OpenPdf=>client, _=>null };
                if (receiver==null ||
                    !policy.Decide(new(site, Purpose.OpenFile, uri.OriginalString, "Pdf", "Client")).Allowed)
                    throw new WorkbenchException(Failure.PolicyDenied);
                using var response = await receiver.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                if (site==Site.OpenPdf && (int)response.StatusCode is >=300 and <400)
                    throw new WorkbenchException(Failure.PolicyDenied);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location != null)
                {
                    uri = new Uri(uri, response.Headers.Location);
                    continue;
                }
                if (!response.IsSuccessStatusCode) throw new WorkbenchException(response.StatusCode switch
                {
                    HttpStatusCode.TooManyRequests => Failure.RateLimited,
                    HttpStatusCode.Unauthorized => Failure.AuthRequired,
                    HttpStatusCode.Forbidden => Failure.AccessLimited,
                    _ => Failure.Offline
                });
                var mime=response.Content.Headers.ContentType?.MediaType;
                if (string.Equals(mime,"text/html",StringComparison.OrdinalIgnoreCase)) throw new WorkbenchException(Failure.LoginPage);
                if (site==Site.OpenPdf && (response.StatusCode!=HttpStatusCode.OK ||
                    !string.Equals(mime,"application/pdf",StringComparison.OrdinalIgnoreCase)))
                    throw new WorkbenchException(Failure.InvalidPdf);
                if (response.Content.Headers.ContentLength > FileLimits.Bytes) throw new WorkbenchException(Failure.TooLarge);
                await using var input = await response.Content.ReadAsStreamAsync(deadline.Token);
                await FileLimits.CopyAsync(input, output, deadline.Token);
                return;
            }
            throw new WorkbenchException(Failure.PolicyDenied);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new WorkbenchException(Failure.TimedOut); }
        catch (HttpRequestException) { throw new WorkbenchException(Failure.Offline); }
    }
    public void Dispose() {fixture?.Dispose();client.Dispose();}
}

public static class FileLimits
{
    public const long Bytes = 128L * 1024 * 1024;
    public static async Task CopyAsync(Stream input, Stream output, CancellationToken token)
    {
        byte[] buffer = new byte[65536];
        long bytes = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, token)) != 0)
        {
            if ((bytes += read) > Bytes) throw new WorkbenchException(Failure.TooLarge);
            await output.WriteAsync(buffer.AsMemory(0, read), token);
        }
    }
}
