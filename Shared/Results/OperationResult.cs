using System.Net;

namespace Shared.Results
{
    /// <summary>
    /// Non-generic operation result with standardised error metadata.
    /// </summary>
    public class OperationResult
    {
        public bool IsSuccess { get; }
        public string? ErrorCode { get; }
        public string? ErrorMessage { get; }
        public HttpStatusCode? StatusCode { get; }

        protected OperationResult(
            bool isSuccess,
            string? errorCode = null,
            string? errorMessage = null,
            HttpStatusCode? statusCode = null)
        {
            IsSuccess = isSuccess;
            ErrorCode = errorCode;
            ErrorMessage = errorMessage;
            StatusCode = statusCode;
        }

        public static OperationResult Success() => new(true);

        public static OperationResult Failure(
            string errorCode,
            string? errorMessage = null,
            HttpStatusCode? statusCode = null)
            => new(false, errorCode, errorMessage, statusCode);
    }

    /// <summary>
    /// Generic operation result that carries a typed value on success.
    /// </summary>
    public sealed class OperationResult<T> : OperationResult
    {
        public T? Value { get; }

        private OperationResult(
            bool isSuccess,
            T? value,
            string? errorCode,
            string? errorMessage,
            HttpStatusCode? statusCode)
            : base(isSuccess, errorCode, errorMessage, statusCode)
        {
            Value = value;
        }

        public static OperationResult<T> Success(T value) =>
            new(true, value, null, null, null);

        public static new OperationResult<T> Failure(
            string errorCode,
            string? errorMessage = null,
            HttpStatusCode? statusCode = null)
            => new(false, default, errorCode, errorMessage, statusCode);
    }
}

