using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Serialization;

namespace Shared.Contracts.Responses
{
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
