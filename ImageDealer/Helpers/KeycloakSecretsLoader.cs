using System;
using System.Collections.Generic;
using System.Text;

namespace ImageDealer.Helpers
{
    public static class KeycloakSecretsLoader
    {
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
