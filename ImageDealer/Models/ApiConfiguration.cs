using System;
using System.Collections.Generic;
using System.Text;

namespace ImageDealer.Models
{
    /// <summary>API base address and endpoint configuration.</summary>
    public class ApiConfiguration
    {
        public const string SectionName = "Api";

        /// <summary>Base URL for the ImageDealer API.</summary>
        public string BaseAddress { get; set; } = string.Empty;

        /// <summary>Relative path for the S3 presigned URL endpoint.</summary>
        public string S3UrlEndpoint { get; set; } = string.Empty;

        /// <summary>Relative path for the Hasura/GraphQL endpoint.</summary>
        public string HasuraEndpoint { get; set; } = string.Empty;
    }
}
