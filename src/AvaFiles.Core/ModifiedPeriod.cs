namespace AvaFiles.Core;

/// <summary>Relative date groups for a folder listing grouped by modification time, newest first.</summary>
public static class ModifiedPeriod
{
    public static readonly string[] Names =
        ["In the future", "Today", "Yesterday", "Earlier this week", "Last week", "Earlier this month",
         "Last month", "Earlier this year", "A long time ago", "Unknown date"];

    /// <summary>Returns the index into <see cref="Names"/> for a modification time.</summary>
    public static int Of(DateTime written, DateTime now, DayOfWeek firstDayOfWeek)
    {
        if (written == default) return 9;
        var today = now.Date;
        var day = written.Date;
        if (day > today) return 0;
        if (day == today) return 1;
        if (day == today.AddDays(-1)) return 2;
        var weekStart = today.AddDays(-(((int)today.DayOfWeek - (int)firstDayOfWeek + 7) % 7));
        if (day >= weekStart) return 3;
        if (day >= weekStart.AddDays(-7)) return 4;
        var monthStart = new DateTime(today.Year, today.Month, 1);
        if (day >= monthStart) return 5;
        if (day >= monthStart.AddMonths(-1)) return 6;
        if (day.Year == today.Year) return 7;
        return 8;
    }
}
