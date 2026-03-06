using Shared.Contracts.NamedPipe;
using Shared.Contracts.Requests;
using Shared.Contracts.Responses;
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Serialization;

namespace Shared.Serialization
{
    /// <summary>
    /// Central System.Text.Json source‑generated context for all shared contracts
    /// used by the ImageDealer service and UI over HTTP and named pipes.
    /// </summary>
    [JsonSerializable(typeof(PipeMessage))]
    [JsonSerializable(typeof(UpdateProductImagesRequest))]
    [JsonSerializable(typeof(UpdateProductImagesResponse))]
    [JsonSerializable(typeof(StatusResponse))]
    [JsonSerializable(typeof(ErrorResponse))]
    [JsonSerializable(typeof(S3PresignedPost))]
    [JsonSerializable(typeof(GenericResponse))]
    [JsonSerializable(typeof(GenericResponse<string>))]
    [JsonSerializable(typeof(GenericResponse<int>))]
    [JsonSerializable(typeof(GenericResponse<bool>))]
    [JsonSerializable(typeof(GenericResponse<Dictionary<string, string>>))]
    [JsonSerializable(typeof(List<string>))]
    [JsonSerializable(typeof(Dictionary<string, string>))]
    [JsonSerializable(typeof(string))]
    [JsonSerializable(typeof(int))]
    [JsonSerializable(typeof(bool))]
    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true)]
    public partial class SharedJsonSerializerContext : JsonSerializerContext
    {
    }
}
