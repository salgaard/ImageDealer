using System.Reflection;
using ImageDealer.Helpers;

namespace ImageDealer.Tests;

public class ImageDealerRenamerTests
{
    [Fact]
    public void ParseProductData_ParsesExpectedFirstEntry()
    {
        var method = typeof(ImageDealerRenamer).GetMethod("ParseProductData", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        var result = method.Invoke(null, Array.Empty<object>()) as System.Collections.IEnumerable;
        Assert.NotNull(result);

        var enumerator = result!.GetEnumerator();
        Assert.True(enumerator.MoveNext());
        var first = enumerator.Current!;

        var laneProp = first.GetType().GetProperty("LaneId", BindingFlags.Public | BindingFlags.Instance);
        var cavityProp = first.GetType().GetProperty("CavityId", BindingFlags.Public | BindingFlags.Instance);
        var dateProp = first.GetType().GetProperty("DateTime", BindingFlags.Public | BindingFlags.Instance);

        Assert.NotNull(laneProp);
        Assert.NotNull(cavityProp);
        Assert.NotNull(dateProp);

        var lane = (string)laneProp!.GetValue(first)!;
        var cavity = (string)cavityProp!.GetValue(first)!;
        var date = (string)dateProp!.GetValue(first)!;

        Assert.Equal("2", lane);
        Assert.Equal("4", cavity);
        Assert.Equal("2026-02-08T23:59:55.004+00:00", date);
    }

    [Fact]
    public void FilenameSanitization_ReplacesColonAndPlus()
    {
        var dateTime = "2026-02-08T23:59:55.004+00:00";
        var laneId = "2";
        var cavityId = "4";

        var safeDate = dateTime.Replace(":", "_").Replace("+", "p");
        var fileName = $"{safeDate}_{laneId}_{cavityId}.png";

        Assert.Equal("2026-02-08T23_59_55.004p00_00_2_4.png", fileName);
    }
}

