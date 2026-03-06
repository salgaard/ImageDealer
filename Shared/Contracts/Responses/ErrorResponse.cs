using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Serialization;

namespace Shared.Contracts.Responses
{
    /// <summary>
    /// Standardized error payload returned from HTTP APIs, including a message,
    /// optional field-level validation details and an optional trace identifier.
    /// </summary>
    public class ErrorResponse
    {
        [JsonPropertyName("message")]
        public string Message { get; set; } = string.Empty;

        [JsonPropertyName("details")]
        public Dictionary<string, string[]>? Details { get; set; }

        [JsonPropertyName("traceId")]
        public string? TraceId { get; set; }
    }
}
