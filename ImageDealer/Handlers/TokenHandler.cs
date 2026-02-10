using ImageDealer.Services;
using System;
using System.Collections.Generic;
using System.Text;

namespace ImageDealer.Handlers
{
    public class TokenHandler : DelegatingHandler
    {
        private readonly IKeycloakTokenCache _tokenCache;

        public TokenHandler(IKeycloakTokenCache tokenCache)
        {
            _tokenCache = tokenCache;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var token = await _tokenCache.GetAccessTokenAsync(cancellationToken);
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            return await base.SendAsync(request, cancellationToken);
        }
    }
}
