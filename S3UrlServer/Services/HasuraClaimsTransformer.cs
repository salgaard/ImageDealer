using Microsoft.AspNetCore.Authentication;
using System.Security.Claims;
using System.Text.Json;

namespace S3UrlServer.Services
{
    public class HasuraClaimsTransformer : IClaimsTransformation
    {
        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            if (principal.HasClaim(c => c.Type == "production_line_id"))
            {
                return Task.FromResult(principal);
            }

            var identity = principal.Identity as ClaimsIdentity;
            var hasuraClaimValue = principal.FindFirst("https://hasura.io/jwt/claims")?.Value;

            if (string.IsNullOrEmpty(hasuraClaimValue))
            {
                return Task.FromResult(principal);
            }

            try
            {
                using var doc = JsonDocument.Parse(hasuraClaimValue);
                var root = doc.RootElement;

                string? GetVal(string key) =>
                    root.TryGetProperty(key, out var prop) ? prop.GetString() : null;

                var lineId = GetVal("x-hasura-production-line-id");
                var custId = GetVal("x-hasura-customer-id");

                if (!string.IsNullOrEmpty(lineId))
                    identity?.AddClaim(new Claim("production_line_id", lineId));

                if (!string.IsNullOrEmpty(custId))
                    identity?.AddClaim(new Claim("customer_id", custId));
            }
            catch
            {
                // Log error or ignore
            }

            return Task.FromResult(principal);
        }
    }
}
