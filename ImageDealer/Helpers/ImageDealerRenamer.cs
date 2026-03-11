using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ImageDealer.Helpers
{
    /// <summary>
    /// Standalone utility to rename images in a folder to match product data (e.g. from Hasura);
    /// invoked via --rename-images and used to generate test image data when needed.
    /// Produces filenames in the new 6-part format (parseable by NewImageFilenameParser) and .ini sidecars.
    /// </summary>
    public static class ImageDealerRenamer
    {
        private const string ErrorType = "ok";
        private const string Id = "0";
        private const string CameraOrientation = "View";

        /// <summary>Renames images in the target folder to match product data (date, lane, cavity) using new format and .ini sidecars.</summary>
        public static void RenameImages()
        {
            string targetDirectory = @"C:\ImageDealerImages\incoming_saved";

            var products = ParseProductData();

            if (!Directory.Exists(targetDirectory))
            {
                Console.WriteLine($"Error: Directory not found: {targetDirectory}");
                return;
            }

            var imageExtensions = ImageDealerConstants.SupportedImageExtensions;
            var files = new DirectoryInfo(targetDirectory)
                .GetFiles()
                .Where(f => imageExtensions.Contains(f.Extension.ToLowerInvariant()))
                .OrderBy(f => f.CreationTime)
                .ToList();

            Console.WriteLine($"Found {files.Count} files and {products.Count} data entries.");

            int countToProcess = Math.Min(files.Count, products.Count);

            for (int i = 0; i < countToProcess; i++)
            {
                try
                {
                    var file = files[i];
                    var data = products[i];

                    if (!TryParseDateTimeToFilenameParts(data.DateTime, out var datePart, out var hourMinSecPart, out var millisecondPart))
                    {
                        Console.WriteLine($"Error processing file index {i}: Could not parse DateTime '{data.DateTime}'");
                        continue;
                    }

                    string newFileName = $"{datePart}_{hourMinSecPart}_{millisecondPart}_{ErrorType}_{Id}_{CameraOrientation}{file.Extension}";
                    string newFullPath = Path.Combine(targetDirectory, newFileName);

                    if (File.Exists(newFullPath))
                    {
                        Console.WriteLine($"[Skipped] Target filename already exists: {newFileName}");
                        continue;
                    }

                    file.MoveTo(newFullPath);
                    WriteIniSidecar(newFullPath, data.LaneId, data.CavityId);
                    Console.WriteLine($"[{i + 1}/{countToProcess}] Renamed to: {newFileName}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error processing file index {i}: {ex.Message}");
                }
            }

            Console.WriteLine("Done.");
        }

        /// <summary>Parses ISO DateTime string into YYYYMMDD, HHMMSS, and millisecond parts for new filename format.</summary>
        private static bool TryParseDateTimeToFilenameParts(string dateTimeStr, out string datePart, out string hourMinSecPart, out string millisecondPart)
        {
            datePart = string.Empty;
            hourMinSecPart = string.Empty;
            millisecondPart = string.Empty;

            if (string.IsNullOrWhiteSpace(dateTimeStr))
                return false;

            if (!DateTime.TryParse(dateTimeStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
                return false;

            datePart = dt.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            hourMinSecPart = dt.ToString("HHmmss", CultureInfo.InvariantCulture);
            millisecondPart = dt.ToString("fff", CultureInfo.InvariantCulture);
            return true;
        }

        /// <summary>Writes .ini sidecar with Lane and Cavity values (parseable by IniSidecarParser).</summary>
        private static void WriteIniSidecar(string imageFilePath, string laneId, string cavityId)
        {
            var iniPath = Path.Combine(Path.GetDirectoryName(imageFilePath) ?? string.Empty, Path.GetFileNameWithoutExtension(imageFilePath) + ".ini");
            var content = $@"[Data\ProductInfo\0003]
Tag = Lane id
Value = {laneId}

[Data\ProductInfo\0004]
Tag = Cavity id
Value = {cavityId}
";
            File.WriteAllText(iniPath, content);
        }

        private class ProductData
        {
            public string LaneId { get; set; } = string.Empty;
            public string CavityId { get; set; } = string.Empty;
            public string DateTime { get; set; } = string.Empty;
        }

        private static List<ProductData> ParseProductData()
        {
            var list = new List<ProductData>();

            string rawData = @"
7
113
2
4
2026-02-08T23:59:55.004+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.19 } ] }
1
NULL
View
View




7
113
1
4
2026-02-08T23:59:55.004+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.7 } ] }
1
NULL
View
View




7
113
2
3
2026-02-08T23:59:55.003+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.91 } ] }
1
NULL
View
View




7
113
1
3
2026-02-08T23:59:55.003+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.38 } ] }
1
NULL
View
View




7
113
2
2
2026-02-08T23:59:55.002+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.17 } ] }
1
NULL
View
View




7
113
1
2
2026-02-08T23:59:55.002+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.91 } ] }
1
NULL
View
View




7
113
1
1
2026-02-08T23:59:55.001+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.09 } ] }
1
NULL
View
View




7
113
2
1
2026-02-08T23:59:55.001+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.16 } ] }
1
NULL
View
View




7
113
2
4
2026-02-08T23:59:50.004+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.46 } ] }
1
NULL
View
View




7
113
1
4
2026-02-08T23:59:50.004+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.89 } ] }
1
NULL
View
View




7
113
1
3
2026-02-08T23:59:50.003+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.31 } ] }
1
NULL
View
View




7
113
2
3
2026-02-08T23:59:50.003+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.68 } ] }
1
NULL
View
View




7
113
2
2
2026-02-08T23:59:50.002+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.23 } ] }
1
NULL
View
View




7
113
1
2
2026-02-08T23:59:50.002+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.06 } ] }
1
NULL
View
View




7
113
2
1
2026-02-08T23:59:50.001+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.95 } ] }
1
NULL
View
View




7
113
1
1
2026-02-08T23:59:50.001+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.55 } ] }
1
NULL
View
View




7
113
2
4
2026-02-08T23:59:45.004+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.64 } ] }
1
NULL
View
View




7
113
1
4
2026-02-08T23:59:45.004+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.56 } ] }
1
NULL
View
View




7
113
2
3
2026-02-08T23:59:45.003+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.8 } ] }
1
NULL
View
View




7
113
1
3
2026-02-08T23:59:45.003+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.93 } ] }
1
NULL
View
View




7
113
1
2
2026-02-08T23:59:45.002+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.96 } ] }
1
NULL
View
View




7
113
2
2
2026-02-08T23:59:45.002+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.55 } ] }
1
NULL
View
View




7
113
2
1
2026-02-08T23:59:45.001+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.77 } ] }
1
NULL
View
View




7
113
1
1
2026-02-08T23:59:45.001+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.18 } ] }
1
NULL
View
View




7
113
2
4
2026-02-08T23:59:40.004+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.6 } ] }
1
NULL
View
View




7
113
1
4
2026-02-08T23:59:40.004+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.95 } ] }
1
NULL
View
View




7
113
2
3
2026-02-08T23:59:40.003+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.53 } ] }
1
NULL
View
View




7
113
1
3
2026-02-08T23:59:40.003+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.77 } ] }
1
NULL
View
View




7
113
2
2
2026-02-08T23:59:40.002+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.78 } ] }
1
NULL
View
View




7
113
1
2
2026-02-08T23:59:40.002+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.39 } ] }
1
NULL
View
View




7
113
2
1
2026-02-08T23:59:40.001+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.74 } ] }
1
NULL
View
View




7
113
1
1
2026-02-08T23:59:40.001+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.18 } ] }
1
NULL
View
View




7
113
2
4
2026-02-08T23:59:35.004+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.47 } ] }
1
NULL
View
View




7
113
1
4
2026-02-08T23:59:35.004+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.23 } ] }
1
NULL
View
View




7
113
1
3
2026-02-08T23:59:35.003+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.81 } ] }
1
NULL
View
View




7
113
2
3
2026-02-08T23:59:35.003+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.93 } ] }
1
NULL
View
View




7
113
2
2
2026-02-08T23:59:35.002+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.69 } ] }
1
NULL
View
View




7
113
1
2
2026-02-08T23:59:35.002+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.43 } ] }
1
NULL
View
View




7
113
2
1
2026-02-08T23:59:35.001+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.34 } ] }
1
NULL
View
View




7
113
1
1
2026-02-08T23:59:35.001+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.86 } ] }
1
NULL
View
View




7
113
1
4
2026-02-08T23:59:30.004+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.13 } ] }
1
NULL
View
View




7
113
2
4
2026-02-08T23:59:30.004+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.62 } ] }
1
NULL
View
View




7
113
1
3
2026-02-08T23:59:30.003+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.61 } ] }
1
NULL
View
View




7
113
2
3
2026-02-08T23:59:30.003+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.8 } ] }
1
NULL
View
View




7
113
1
2
2026-02-08T23:59:30.002+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.15 } ] }
1
NULL
View
View




7
113
2
2
2026-02-08T23:59:30.002+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.22 } ] }
1
NULL
View
View




7
113
1
1
2026-02-08T23:59:30.001+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.88 } ] }
1
NULL
View
View




7
113
2
1
2026-02-08T23:59:30.001+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.4 } ] }
1
NULL
View
View




7
113
2
4
2026-02-08T23:59:25.004+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.96 } ] }
1
NULL
View
View




7
113
1
4
2026-02-08T23:59:25.004+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.62 } ] }
1
NULL
View
View




7
113
1
3
2026-02-08T23:59:25.003+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
true
NULL
[ ""Label position"" ]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.44 } ] }
1
NULL
View
View




7
113
2
3
2026-02-08T23:59:25.003+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
true
NULL
[ ""Dent"" ]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.12 } ] }
1
NULL
View
View




7
113
2
2
2026-02-08T23:59:25.002+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.29 } ] }
1
NULL
View
View




7
113
1
2
2026-02-08T23:59:25.002+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.82 } ] }
1
NULL
View
View




7
113
2
1
2026-02-08T23:59:25.001+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.78 } ] }
1
NULL
View
View




7
113
1
1
2026-02-08T23:59:25.001+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.88 } ] }
1
NULL
View
View




7
113
2
4
2026-02-08T23:59:20.004+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.68 } ] }
1
NULL
View
View




7
113
1
4
2026-02-08T23:59:20.004+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.97 } ] }
1
NULL
View
View




7
113
2
3
2026-02-08T23:59:20.003+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.25 } ] }
1
NULL
View
View




7
113
1
3
2026-02-08T23:59:20.003+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
true
NULL
[ ""Label position"" ]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.85 } ] }
1
NULL
View
View




7
113
2
2
2026-02-08T23:59:20.002+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.97 } ] }
1
NULL
View
View




7
113
1
2
2026-02-08T23:59:20.002+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.08 } ] }
1
NULL
View
View




7
113
2
1
2026-02-08T23:59:20.001+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.98 } ] }
1
NULL
View
View




7
113
1
1
2026-02-08T23:59:20.001+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.35 } ] }
1
NULL
View
View




7
113
2
4
2026-02-08T23:59:15.004+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.47 } ] }
1
NULL
View
View




7
113
1
4
2026-02-08T23:59:15.004+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.46 } ] }
1
NULL
View
View




7
113
1
3
2026-02-08T23:59:15.003+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.62 } ] }
1
NULL
View
View




7
113
2
3
2026-02-08T23:59:15.003+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.03 } ] }
1
NULL
View
View




7
113
2
2
2026-02-08T23:59:15.002+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.11 } ] }
1
NULL
View
View




7
113
1
2
2026-02-08T23:59:15.002+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.69 } ] }
1
NULL
View
View




7
113
2
1
2026-02-08T23:59:15.001+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.48 } ] }
1
NULL
View
View




7
113
1
1
2026-02-08T23:59:15.001+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.47 } ] }
1
NULL
View
View




7
113
2
4
2026-02-08T23:59:10.004+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.46 } ] }
1
NULL
View
View




7
113
1
4
2026-02-08T23:59:10.004+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.08 } ] }
1
NULL
View
View




7
113
2
3
2026-02-08T23:59:10.003+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.73 } ] }
1
NULL
View
View




7
113
1
3
2026-02-08T23:59:10.003+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
true
NULL
[ ""Dent"" ]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.47 } ] }
1
NULL
View
View




7
113
1
2
2026-02-08T23:59:10.002+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.11 } ] }
1
NULL
View
View




7
113
2
2
2026-02-08T23:59:10.002+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.15 } ] }
1
NULL
View
View




7
113
2
1
2026-02-08T23:59:10.001+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.63 } ] }
1
NULL
View
View




7
113
1
1
2026-02-08T23:59:10.001+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
true
NULL
[ ""Dent"" ]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.08 } ] }
1
NULL
View
View




7
113
2
4
2026-02-08T23:59:05.004+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.12 } ] }
1
NULL
View
View




7
113
1
4
2026-02-08T23:59:05.004+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.98 } ] }
1
NULL
View
View




7
113
2
3
2026-02-08T23:59:05.003+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.52 } ] }
1
NULL
View
View




7
113
1
3
2026-02-08T23:59:05.003+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.83 } ] }
1
NULL
View
View




7
113
2
2
2026-02-08T23:59:05.002+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.06 } ] }
1
NULL
View
View




7
113
1
2
2026-02-08T23:59:05.002+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.26 } ] }
1
NULL
View
View




7
113
2
1
2026-02-08T23:59:05.001+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.04 } ] }
1
NULL
View
View




7
113
1
1
2026-02-08T23:59:05.001+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.53 } ] }
1
NULL
View
View




7
113
1
4
2026-02-08T23:59:00.004+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.89 } ] }
1
NULL
View
View




7
113
2
4
2026-02-08T23:59:00.004+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.74 } ] }
1
NULL
View
View




7
113
1
3
2026-02-08T23:59:00.003+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.1 } ] }
1
NULL
View
View




7
113
2
3
2026-02-08T23:59:00.003+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.04 } ] }
1
NULL
View
View




7
113
1
2
2026-02-08T23:59:00.002+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.24 } ] }
1
NULL
View
View




7
113
2
2
2026-02-08T23:59:00.002+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.91 } ] }
1
NULL
View
View




7
113
2
1
2026-02-08T23:59:00.001+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.82 } ] }
1
NULL
View
View




7
113
1
1
2026-02-08T23:59:00.001+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.04 } ] }
1
NULL
View
View




7
113
2
4
2026-02-08T23:58:55.004+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.09 } ] }
1
NULL
View
View




7
113
1
4
2026-02-08T23:58:55.004+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.31 } ] }
1
NULL
View
View




7
113
2
3
2026-02-08T23:58:55.003+00:00
Standard Product
1770816591
ORD-1770584400000-L2
1770816590
false
NULL
[]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 101.69 } ] }
1
NULL
View
View




7
113
1
3
2026-02-08T23:58:55.003+00:00
Standard Product
1770816589
ORD-1770584400000-L1
1770816588
true
NULL
[ ""Dent"" ]
5
{ ""measurements"": [ { ""name"": ""weight"", ""unit"": ""g"", ""value"": 100.39 } ] }
1
NULL
View
View
";

            var blocks = Regex.Split(rawData, @"\r?\n\s*\r?\n")
                              .Where(b => !string.IsNullOrWhiteSpace(b))
                              .ToList();

            foreach (var block in blocks)
            {
                var lines = block.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                                 .Select(l => l.Trim())
                                 .ToArray();

                if (lines.Length >= 5)
                {
                    list.Add(new ProductData
                    {
                        LaneId = lines[2],
                        CavityId = lines[3],
                        DateTime = lines[4]
                    });
                }
            }

            return list;
        }
    }
}
