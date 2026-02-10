namespace ImageDealer.Models.Keycloak
{
    public class KeycloakOptions
    {
        public const string SectionName = "Keycloak";

        public string AuthEndpoint { get; set; } = string.Empty;
        public string ClientId { get; set; } = string.Empty;

        public string Username { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
    }
}
