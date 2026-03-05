using System;
using System.Collections.Generic;
using System.Text;

namespace Shared.Contracts.Responses
{
    public class StatusResponse
    {
        public string Status { get; set; } = "Unknown";
        public bool AutoEnabled { get; set; }

        public FolderGroup Folders { get; set; } = new();

        public bool NetworkOnline { get; set; }
        public DateTimeOffset? LastNetworkCheckUtc { get; set; }

        public string[] PendingProductUpdateKeys { get; set; } = Array.Empty<string>();
        public string[] FailedProductUpdateKeys { get; set; } = Array.Empty<string>();
        public string[] DeadLetterProductUpdateKeys { get; set; } = Array.Empty<string>();
        public int CompressionRetryConsecutiveFailures { get; set; }
        public int ProductUpdateConsecutiveFailures { get; set; }
        public int UploadStagingRetryConsecutiveFailures { get; set; }
    }

    public class FolderGroup
    {
        public FolderFiles Incoming { get; set; } = new();
        public FolderFiles Processing { get; set; } = new();
        public FolderFiles Uploadable { get; set; } = new();
        public FolderFiles Failed { get; set; } = new();
        public FolderFiles CompressionFailed { get; set; } = new();
        public FolderFiles UploadFailed { get; set; } = new();
        public FolderFiles UploadStagingFailed { get; set; } = new();
    }

    public class FolderFiles
    {
        public string[] Files { get; set; } = Array.Empty<string>();
    }
}
