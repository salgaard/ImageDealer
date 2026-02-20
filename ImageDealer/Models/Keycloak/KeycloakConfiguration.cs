namespace ImageDealer.Models.Keycloak
{
    public class KeycloakConfiguration
    {
        public const string SectionName = "Keycloak";
        public string BaseAddress { get; set; } = string.Empty;
        public string AuthEndpoint { get; set; } = string.Empty;
        public string ClientId { get; set; } = string.Empty;

        public string Username { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
    }
}
