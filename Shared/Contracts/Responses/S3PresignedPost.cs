using System;
using System.Collections.Generic;
using System.Text;

namespace Shared.Contracts.Responses
{
    /// <summary>
    /// Minimal description of a presigned POST upload to S3,
    /// including the form URL, fields and expiry timestamp.
    /// </summary>
    public sealed class S3PresignedPost
    {
        public string Url { get; init; } = default!;
        public IReadOnlyDictionary<string, string> Fields { get; init; } = default!;
        public DateTime ExpiresAtUtc { get; init; }
    }
}
