using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Serialization;

namespace Shared.Contracts.Requests
{
    /// <summary>
    /// Request payload sent to the Products API to associate one or more
    /// image keys with product records.
    /// </summary>
    public class UpdateProductImagesRequest
    {
        [JsonPropertyName("images")]
        public List<string> Images { get; set; } = new();
    }
}
