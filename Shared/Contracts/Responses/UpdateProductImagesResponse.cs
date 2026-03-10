using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Serialization;

namespace Shared.Contracts.Responses
{
    /// <summary>
    /// Response contract returned from the Products API after a batch image
    /// update, including counts and optional error details.
    /// </summary>
    public class UpdateProductImagesResponse
    {
        [JsonPropertyName("message")]
        public string Message { get; set; } = string.Empty;

        [JsonPropertyName("affectedRows")]
        public int AffectedRows { get; set; }

        [JsonPropertyName("groupsProcessed")]
        public int GroupsProcessed { get; set; }

        [JsonPropertyName("successful")]
        public int? Successful { get; set; }

        [JsonPropertyName("failed")]
        public int? Failed { get; set; }

        [JsonPropertyName("errors")]
        public List<string>? Errors { get; set; }

        [JsonIgnore]
        public bool IsSuccess => Failed == null || Failed == 0;

        [JsonIgnore]
        public bool IsPartialSuccess => Failed > 0 && Successful > 0;

        [JsonIgnore]
        public bool IsFullFailure => Failed > 0 && (Successful == null || Successful == 0);
    }
}
