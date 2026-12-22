using System.Net;
namespace ResearchWorkbench.Infrastructure;

public sealed class SampleSource(byte[] pdf) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
    {
        if (request.RequestUri?.AbsoluteUri!="https://sample.invalid/open") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(pdf) });
    }
}
