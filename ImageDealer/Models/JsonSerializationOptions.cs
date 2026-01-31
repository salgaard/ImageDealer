using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace ImageDealer.Models
{
    internal static class JsonSerializationOptions
    {
        public static readonly JsonSerializerOptions Default = new JsonSerializerOptions
        {
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
            PropertyNameCaseInsensitive = true
        };
    }
}
