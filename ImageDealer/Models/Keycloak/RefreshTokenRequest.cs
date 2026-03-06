namespace ImageDealer.Models.Keycloak
{
    /// <summary>Keycloak refresh token grant request.</summary>
    public class RefreshTokenRequest
    {
        public string RefreshToken { get; set; } = string.Empty;
    }
}
