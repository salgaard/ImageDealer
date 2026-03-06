namespace ImageDealer.Models.Keycloak
{
    /// <summary>Keycloak OIDC configuration for authentication and token refresh.</summary>
    public class KeycloakConfiguration
    {
        public const string SectionName = "Keycloak";

        /// <summary>Keycloak server base URL.</summary>
        public string BaseAddress { get; set; } = string.Empty;

        /// <summary>Relative path for the token endpoint.</summary>
        public string AuthEndpoint { get; set; } = string.Empty;

        /// <summary>OIDC client ID.</summary>
        public string ClientId { get; set; } = string.Empty;

        /// <summary>Service account username (loaded from secrets file).</summary>
        public string Username { get; set; } = string.Empty;

        /// <summary>Service account password (loaded from secrets file).</summary>
        public string Password { get; set; } = string.Empty;
    }
}
