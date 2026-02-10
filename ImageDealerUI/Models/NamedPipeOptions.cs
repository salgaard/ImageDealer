using System;
using System.Collections.Generic;
using System.Text;

namespace ImageDealerUI.Models
{
    public sealed class NamedPipeOptions
    {
        public const string SectionName = "NamedPipeOptions";

        public string Name { get; set; } = string.Empty;
        public int ConnectTimeoutMs { get; set; }
        public string NamedPipeAuthToken { get; set; } = string.Empty;
        public bool UsePersistentConnection { get; set; }
    }
}
