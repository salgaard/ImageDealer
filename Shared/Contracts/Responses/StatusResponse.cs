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
    }

    public class FolderGroup
    {
        public FolderFiles Incoming { get; set; } = new();
        public FolderFiles Processing { get; set; } = new();
        public FolderFiles Compressed { get; set; } = new();
        public FolderFiles Failed { get; set; } = new();
    }

    public class FolderFiles
    {
        public string[] Files { get; set; } = Array.Empty<string>();
    }
}
