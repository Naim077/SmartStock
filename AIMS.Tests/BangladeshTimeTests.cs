using AIMS.Entities;
using Xunit;

namespace AIMS.Tests;

public sealed class BangladeshTimeTests
{
    [Fact]
    public void ToBangladeshTime_AddsSixHoursAndCanCrossIntoNextDay()
    {
        var utc = new DateTime(2026, 12, 31, 20, 30, 0, DateTimeKind.Utc);

        var local = utc.ToBangladeshTime();

        Assert.Equal(new DateTime(2027, 1, 1, 2, 30, 0), local);
        Assert.Equal(DateTimeKind.Unspecified, local.Kind);
    }

    [Fact]
    public void ToBangladeshTime_TreatsSqlUnspecifiedDateTimeAsUtc()
    {
        // SQL Server datetime2 values are materialized with DateTimeKind.Unspecified.
        var sqlUtc = new DateTime(2027, 1, 1, 18, 0, 0, DateTimeKind.Unspecified);

        var local = sqlUtc.ToBangladeshTime();

        Assert.Equal(new DateTime(2027, 1, 2, 0, 0, 0), local);
    }

    [Fact]
    public void BusinessTimeZone_IsBangladeshUtcPlusSix()
    {
        Assert.Equal("Asia/Dhaka", BangladeshTime.TimeZoneId);
        Assert.Equal(TimeSpan.FromHours(6), BangladeshTime.UtcOffset);
        Assert.Equal(TimeSpan.FromHours(6), BangladeshTime.Zone.GetUtcOffset(
            new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
    }
}
