using System.Text.Json.Serialization;

namespace Shared.Contracts.Responses
{
    /// <summary>
    /// Generic response for simple success/error messages
    /// </summary>
    public class GenericResponse
    {
        [JsonPropertyName("success")]
        public bool Success { get; set; }

        [JsonPropertyName("message")]
        public string Message { get; set; } = string.Empty;

        public static GenericResponse Ok(string message = "Success") => new()
        {
            Success = true,
            Message = message
        };

        public static GenericResponse Fail(string message) => new()
        {
            Success = false,
            Message = message
        };
    }

    /// <summary>
    /// Generic response with data payload
    /// </summary>
    public class GenericResponse<T>
    {
        [JsonPropertyName("success")]
        public bool Success { get; set; }

        [JsonPropertyName("message")]
        public string Message { get; set; } = string.Empty;

        [JsonPropertyName("data")]
        public T? Data { get; set; }

        public static GenericResponse<T> Ok(T data, string message = "Success") => new()
        {
            Success = true,
            Message = message,
            Data = data
        };

        public static GenericResponse<T> Fail(string message) => new()
        {
            Success = false,
            Message = message
        };
    }
}