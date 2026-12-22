namespace SkeinRss.Services.Api;

/// <summary>
/// gRPC marks its requests as HTTP/2. Over plain http:// that makes the client open an HTTP/2
/// connection without negotiation, which Kestrel rejects with HTTP_1_1_REQUIRED. gRPC-Web only
/// needs HTTP/1.1, so start from 1.1 and let HTTPS upgrade to HTTP/2 when the server offers it.
/// </summary>
public sealed class Http11Handler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Version = System.Net.HttpVersion.Version11;
        request.VersionPolicy = HttpVersionPolicy.RequestVersionOrHigher;
        return base.SendAsync(request, cancellationToken);
    }
}
