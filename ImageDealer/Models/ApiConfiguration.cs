using System;
using System.Collections.Generic;
using System.Text;

namespace ImageDealer.Models
{
    public class ApiConfiguration
    {
        public const string SectionName = "Api";

        public string BaseAddress { get; set; } = string.Empty;
        public string S3UrlEndpoint { get; set; } = string.Empty;

        public string HasuraEndpoint { get; set; } = string.Empty;
    }
}
