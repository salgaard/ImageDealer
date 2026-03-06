using System;
using System.Collections.Generic;
using System.Text;

namespace ImageDealer.Helpers
{
    /// <summary>
    /// Loads Keycloak username and password from a simple text file (e.g. keycloak_secrets.txt)
    /// with "username:" and "password:" lines for use by the token service.
    /// </summary>
    public static class KeycloakSecretsLoader
    {
        /// <summary>Loads username and password from a text file with "username:" and "password:" lines.</summary>
        public static (string Username, string Password) Load(string filePath)
        {
            if (!File.Exists(filePath)) return (string.Empty, string.Empty);

            var lines = File.ReadAllLines(filePath);
            string username = string.Empty;
            string password = string.Empty;

            foreach (var line in lines)
            {
                if (line.StartsWith("username:", StringComparison.OrdinalIgnoreCase))
                {
                    username = line.Split(':', 2)[1].Trim();
                }
                else if (line.StartsWith("password:", StringComparison.OrdinalIgnoreCase))
                {
                    password = line.Split(':', 2)[1].Trim();
                }
            }

            return (username, password);
        }
    }
}
