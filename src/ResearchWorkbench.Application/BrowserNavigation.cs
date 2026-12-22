using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Application;

/// <summary>I02. Only the address bar supplies text. Never use the library query as a fallback.</summary>
public static class BrowserNavigation
{
    public static Uri? ParseAddress(string input)
    {
        string value=input.Trim();
        if (value.Length==0 || value.Any(char.IsWhiteSpace) || value.StartsWith('/') || value.Contains('\\')) return null;
        bool explicitScheme=value.Contains("://",StringComparison.Ordinal);
        if (!explicitScheme) value="https://"+value;
        if (!TryWebUri(value,out var uri)) return null;
        if (!explicitScheme && !uri!.Host.Contains('.') && !uri.IsLoopback && uri.HostNameType!=UriHostNameType.IPv6)
            return null;
        return uri;
    }

    internal static bool TryWebUri(string address, out Uri? uri)
    {
        return Uri.TryCreate(address,UriKind.Absolute,out uri) &&
            uri.Scheme is "https" or "http" && uri.Host.Length>0 && uri.UserInfo.Length==0 &&
            !address.Any(char.IsControl) && !address.Contains('\\');
    }

    public static Site Source(string host) => host switch
    {
        "scholar.google.com"=>Site.Scholar,
        "www.cnki.net" or "oversea.cnki.net" or "kns.cnki.net"=>Site.Cnki,
        _=>Site.Web
    };
}
