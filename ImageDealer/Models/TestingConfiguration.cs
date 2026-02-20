using System;
using System.Collections.Generic;
using System.Text;

namespace ImageDealer.Models
{
    public class TestingConfiguration
    {
        public const string SectionName = "Testing";
        public bool Enabled { get; set; }
        public bool OnlyImageDealer { get; set; }
        public string TestImagesPath { get; set; } = string.Empty;
        public double TestIntervalSeconds { get; set; }
        public TestPcSettings TestPC { get; set; } = new();
    }

    public class TestPcSettings
    {
        public bool Enabled { get; set; }
        public string BaseAddress { get; set; } = string.Empty;
        public string KeycloakBaseAddress { get; set; } = string.Empty;
        public string ApiBaseAddress { get; set; } = string.Empty;
    }
}
