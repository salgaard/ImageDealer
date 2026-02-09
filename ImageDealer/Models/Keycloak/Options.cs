namespace ImageDealer.Models.Keycloak
{
    public class Options
    {
        public const string SectionName = "Keycloak";

        public string TokenEndpoint { get; set; } = string.Empty;
        public string ClientId { get; set; } = string.Empty;

        public string Username { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
    }
}
