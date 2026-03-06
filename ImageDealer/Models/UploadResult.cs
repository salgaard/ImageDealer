using System;
using System.Collections.Generic;
using System.Text;

namespace ImageDealer.Models
{
    /// <summary>Reason for an upload failure when Success is false.</summary>
    public enum UploadFailureReason
    {
        None = 0,
        NetworkUnavailable = 1,
        RemoteError = 2,
        FileNotFound = 3,
        PresignedUrlError = 4,
        Unknown = 5
    }

    /// <summary>Result of a single image upload to S3 via presigned POST.</summary>
    public class UploadResult
    {
        /// <summary>True if the upload succeeded.</summary>
        public bool Success { get; set; }

        /// <summary>S3 key of the uploaded file when successful.</summary>
        public string? S3Key { get; set; } = string.Empty;

        /// <summary>Reason for failure when Success is false.</summary>
        public UploadFailureReason FailureReason { get; set; } = UploadFailureReason.None;
    }
}
