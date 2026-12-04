using Xunit;

namespace AvaFiles.Core.Tests;

public sealed class ModifiedPeriodTests
{
    // Thursday 2026-12-17 14:00.
    static readonly DateTime Now = new(2026, 12, 17, 14, 0, 0);

    [Theory]
    [InlineData("2026-12-18 08:00", "In the future")]
    [InlineData("2026-12-17 00:01", "Today")]
    [InlineData("2026-12-16 23:59", "Yesterday")]
    [InlineData("2026-12-14 09:00", "Earlier this week")]
    [InlineData("2026-12-13 09:00", "Last week")]
    [InlineData("2026-12-07 09:00", "Last week")]
    [InlineData("2026-12-06 09:00", "Earlier this month")]
    [InlineData("2026-11-01 09:00", "Last month")]
    [InlineData("2026-10-31 09:00", "Earlier this year")]
    [InlineData("2025-12-31 09:00", "A long time ago")]
    public void GroupsByCalendarPeriod(string written, string expected) =>
        Assert.Equal(expected, ModifiedPeriod.Names[ModifiedPeriod.Of(DateTime.Parse(written), Now, DayOfWeek.Monday)]);

    [Fact]
    public void WeekFollowsTheFirstDayOfTheWeek()
    {
        var sunday = new DateTime(2026, 12, 13, 9, 0, 0);
        Assert.Equal("Last week", ModifiedPeriod.Names[ModifiedPeriod.Of(sunday, Now, DayOfWeek.Monday)]);
        Assert.Equal("Earlier this week", ModifiedPeriod.Names[ModifiedPeriod.Of(sunday, Now, DayOfWeek.Sunday)]);
    }

    [Fact]
    public void UnknownTimeHasItsOwnGroup() =>
        Assert.Equal("Unknown date", ModifiedPeriod.Names[ModifiedPeriod.Of(default, Now, DayOfWeek.Monday)]);
}
