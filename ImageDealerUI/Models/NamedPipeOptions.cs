using System;
using System.Collections.Generic;
using System.Text;

namespace ImageDealerUI.Models
{
    /// <summary>
    /// Configuration options for connecting the UI to the ImageDealer
    /// named pipe server.
    /// </summary>
    public sealed class NamedPipeOptions
    {
        public const string SectionName = "NamedPipeOptions";

        /// <summary>Name of the named pipe to connect to.</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>Connection timeout in milliseconds.</summary>
        public int ConnectTimeoutMs { get; set; }

        /// <summary>Optional auth token for pipe access.</summary>
        public string NamedPipeAuthToken { get; set; } = string.Empty;

        /// <summary>Whether to attempt persistent connection.</summary>
        public bool UsePersistentConnection { get; set; }
    }
}
