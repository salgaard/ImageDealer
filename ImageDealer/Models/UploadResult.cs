using System;
using System.Collections.Generic;
using System.Text;

namespace ImageDealer.Models
{
    public class UploadResult
    {
        public bool Success { get; set; }
        public string? S3Key { get; set; } = string.Empty;
    }
}
