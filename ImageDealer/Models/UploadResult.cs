using System;
using System.Collections.Generic;
using System.Text;

namespace ImageDealer.Models
{
    public enum UploadFailureReason
    {
        None = 0,
        NetworkUnavailable = 1,
        RemoteError = 2,
        FileNotFound = 3,
        PresignedUrlError = 4,
        Unknown = 5
    }

    public class UploadResult
    {
        public bool Success { get; set; }
        public string? S3Key { get; set; } = string.Empty;
        public UploadFailureReason FailureReason { get; set; } = UploadFailureReason.None;
    }
}
