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
        public int BatchSize { get; set; }
    }
}
