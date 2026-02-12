using ImageDealer.Models.Keycloak;
using Shared.Contracts.Responses;
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Serialization;

namespace ImageDealer.Serialization
{
    [JsonSerializable(typeof(TokenResponse))]
    [JsonSourceGenerationOptions(
            PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNameCaseInsensitive = true)]
    public partial class AppJsonSerializerContext : JsonSerializerContext
    {
    }
}
