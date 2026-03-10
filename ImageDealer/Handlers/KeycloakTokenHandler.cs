using ImageDealer.Services;
using System;
using System.Collections.Generic;
using System.Text;

namespace ImageDealer.Handlers
{
    /// <summary>
    /// HTTP message handler that attaches the current Keycloak access token to
    /// outbound API requests as a Bearer header.
    /// </summary>
    public class KeycloakTokenHandler : DelegatingHandler
    {
        private readonly IKeycloakTokenCache _tokenCache;

        /// <summary>Creates the handler with the token cache used to obtain Bearer tokens for API requests.</summary>
        public KeycloakTokenHandler(IKeycloakTokenCache tokenCache)
        {
            _tokenCache = tokenCache;
        }

        /// <summary>Adds the current Bearer token to the request and sends it.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var token = await _tokenCache.GetAccessTokenAsync(cancellationToken);

            if (!string.IsNullOrEmpty(token))
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            return await base.SendAsync(request, cancellationToken);
        }
    }
}
