using S3UrlServer.Services;

namespace S3UrlServer.Handlers
{
    public class KeycloakTokenHandler : DelegatingHandler
    {
        private readonly ITokenAccessor _tokenAccessor;

        public KeycloakTokenHandler(ITokenAccessor tokenAccessor)
        {
            _tokenAccessor = tokenAccessor;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var token = _tokenAccessor.GetToken();

            if (!string.IsNullOrEmpty(token))
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            return await base.SendAsync(request, cancellationToken);
        }
    }
}
