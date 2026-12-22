using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;
using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Application;

public enum Purpose { Page, Resource, Authentication, Preview, Download, OpenFile, Metadata, Frame, Popup, Protocol, Drop, PdfLink, Worker, Browse }
public record Rule(Site Site, Purpose Purpose, string Host, string Path, string Type, string Owner,
    DateTimeOffset Until, int Port = 443, bool Auth = false);
public record AccessRequest(Site Site, Purpose Purpose, string Address, string Type, string Owner,
    DateTimeOffset? AuthUntil = null, string Method = "GET");
public record Verdict(bool Allowed, string Host, string Reason);

/// <summary>I03. A decision is valid for one request, never a browsing grant.</summary>
public sealed class AccessPolicy(IEnumerable<Rule> entries, bool webBrowsing=false)
{
    private readonly Rule[] rules = entries.ToArray();
    private readonly ConcurrentDictionary<Site, bool> disabled = new();
    public bool Enabled(Site site) => rules.Any(r => r.Site == site) && !disabled.GetValueOrDefault(site);
    public void Enable(Site site, bool enabled) => disabled[site] = !enabled;

    public bool CanBrowse(Site site) => webBrowsing && site is Site.Scholar or Site.Cnki && Enabled(site);

    // A single identifier, never a general path prefix. Check the original URL before URI normalization.
    private static readonly Regex ArxivPdf = new(
        @"\Ahttps://arxiv\.org/pdf/(?:[0-9]{2}(?:0[1-9]|1[0-2])\.[0-9]{4,5}|[a-z][a-z-]{0,24}(?:\.[A-Z]{2})?/[0-9]{2}(?:0[1-9]|1[0-2])[0-9]{3})(?:v[1-9][0-9]{0,5})?(?:\.pdf)?\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    public bool CanReceiveArxiv(string address) =>
        Decide(new(Site.OpenPdf,Purpose.OpenFile,address,"Pdf","Client")).Allowed;

    // A browser offer can only be used by the foreground WebView's native download callback.
    // It never grants the independent HTTP client an address to fetch.
    public bool CanOfferPaper(Site site,string address,string mime,string suggested,ulong? bytes)
    {
        if(!CanBrowse(site) || !BrowserNavigation.TryWebUri(address,out var uri) ||
            uri!.IsLoopback || bytes is >128UL*1024*1024)return false;
        string type=mime.Split(';')[0].Trim().ToLowerInvariant();
        return type is "application/pdf" or "application/x-pdf" ||
            (type is "application/octet-stream" or "binary/octet-stream" or "" &&
            (suggested.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase) ||
             uri.AbsolutePath.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase)));
    }

    public Verdict Decide(AccessRequest request)
    {
        string host = "未知主机";
        Verdict No(string reason) => new(false, host, reason);
        var raw = request.Address;
        // WebView2 owns ordinary HTTP(S) browsing. This grants no host download or reader access.
        if (request.Purpose==Purpose.Browse)
        {
            if (!CanBrowse(request.Site) || request.Owner!="Side" || request.Type!="Document" ||
                !BrowserNavigation.TryWebUri(raw,out var target)) return No("仅允许在浏览器内打开网页");
            return new(true,target!.IdnHost,"网页浏览");
        }
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 8192 || raw.Any(char.IsControl) ||
            !Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.HostNameType != UriHostNameType.Dns)
            return No("无法确认目标");
        host = uri.IdnHost;
        if (!Enabled(request.Site)) return No("来源未启用");
        if (request.Method != "GET" || uri.Scheme != "https" || uri.Port != 443 || uri.IsLoopback ||
            uri.UserInfo.Length > 0 || !host.Contains('.') || host.EndsWith(".local") || host.EndsWith('.') ||
            raw.Contains('\\') || raw.Split('?', '#')[0] is var route &&
            (route.Contains('%') || route.Contains("/./") || route.Contains("/../") || route.Contains('@')))
            return No("地址或请求方式不符合规则");
        if (request.Purpose is Purpose.Popup or Purpose.Drop or Purpose.Frame or Purpose.Protocol or Purpose.Worker or Purpose.PdfLink)
            return No("此操作不允许打开网页");
        var now = DateTimeOffset.UtcNow;
        bool arxiv=request.Site==Site.OpenPdf;
        if(arxiv && (request.Purpose!=Purpose.OpenFile || request.Owner!="Client" || request.Type!="Pdf" ||
            !ArxivPdf.IsMatch(raw)))return No("仅支持单篇 arXiv 公开 PDF");
        foreach (var r in rules)
        {
            if (r.Site != request.Site || r.Purpose != request.Purpose || r.Owner != request.Owner ||
                r.Type != request.Type || r.Host != host || r.Port != uri.Port ||
                r.Path != (arxiv?"/pdf/":uri.AbsolutePath) || r.Until <= now)
                continue;
            if ((r.Auth || r.Purpose == Purpose.Authentication) && !(request.AuthUntil > now)) return No("认证已过期");
            return new(true, host, "已准入");
        }
        return No("主机、路径或用途未获准入");
    }

    // I02 accepts a site only. The user's local query never enters the navigation request.
    public Uri HomePage(Site site)
    {
        string address = site switch
        {
            Site.Scholar => "https://scholar.google.com/",
            Site.Cnki => "https://www.cnki.net/",
            Site.Fixture => "https://sample.invalid/",
            _ => throw new WorkbenchException(Failure.PolicyDenied)
        };
        if (!Decide(new(site, Purpose.Page, address, "Document", "Side")).Allowed)
            throw new WorkbenchException(Failure.PolicyDenied);
        return new Uri(address);
    }
}

public interface IApprovedFetch
{
    Task ReceiveAsync(Uri uri, Site site, Stream output, CancellationToken token);
}
