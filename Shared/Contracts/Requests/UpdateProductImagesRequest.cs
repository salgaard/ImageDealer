using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Serialization;

namespace Shared.Contracts.Requests
{
    public class UpdateProductImagesRequest
    {
        [JsonPropertyName("images")]
        public List<string> Images { get; set; } = new();
    }
}
