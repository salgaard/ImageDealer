using Shared.Contracts.NamedPipe;
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace Shared.Serialization
{
    /// <summary>
    /// Convenience helper for JSON serialization using source-generated context
    /// </summary>
    public static class JsonHelper
    {
        public static string Serialize<T>(T value) where T : class
        {
            return JsonSerializer.Serialize(value, SharedJsonSerializerContext.Default.Options);
        }

        public static T? Deserialize<T>(string json) where T : class
        {
            return JsonSerializer.Deserialize<T>(json, SharedJsonSerializerContext.Default.Options);
        }

        public static JsonSerializerOptions Options => SharedJsonSerializerContext.Default.Options;
    }
}
