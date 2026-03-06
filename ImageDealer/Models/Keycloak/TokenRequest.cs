namespace ImageDealer.Models
{
    /// <summary>Keycloak password grant request (username/password for initial login).</summary>
    public class KeycloakTokenRequest
    {
        public string Username { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
    }
}
