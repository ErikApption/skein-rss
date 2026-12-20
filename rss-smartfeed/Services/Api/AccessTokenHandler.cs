using System.Net.Http.Headers;
using Uno.Extensions.Authentication;

namespace RssSmartfeed.Services.Api;

/// <summary>Adds the OIDC access token to every API request.</summary>
public sealed class AccessTokenHandler(ITokenCache tokens) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var token = await tokens.AccessTokenAsync(cancellationToken);
        if (!string.IsNullOrEmpty(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await base.SendAsync(request, cancellationToken);
    }
}
