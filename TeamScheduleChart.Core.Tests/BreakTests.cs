namespace TeamScheduleChart.Core.Tests;

public sealed class BreakTests
{
    private static readonly WorkCalendar Calendar =
        new([], [DayOfWeek.Saturday, DayOfWeek.Sunday], new(9, 0), new(18, 0))
        {
            Breaks = [new(new(12, 0), new(12, 45)), new(new(17, 30), new(18, 30))],
        };

    private static readonly DateOnly Friday = new(2026, 12, 18);

    // 金曜 0 時からの時間
    private static (double, double)[] Hours(VisibleTimeline t, TimeSpan shift = default, WorkCalendar? calendar = null) =>
        [.. t.NonWorkingRanges(calendar ?? Calendar, shift).Select(r => (Hour(r.Start), Hour(r.End)))];

    private static double Hour(DateTime time) => (time - Friday.ToDateTime(TimeOnly.MinValue)).TotalHours;

    [Fact]
    public void 休憩は隠さずに塗りつぶす()
    {
        var t = VisibleTimeline.Build([Friday, Friday.AddDays(3)], Calendar, [], hide: true);
        Assert.Equal(18, t.Length.TotalHours);
        // 終業をまたぐ休憩は、終業後とまとめる。省いた時間は軸に出ないので、またいでよい
        Assert.Equal([(12, 12.75), (17.5, 72 + 9), (72 + 12, 72 + 12.75), (72 + 17.5, 72 + 18)], Hours(t));
    }

    [Fact]
    public void 稼働時間外と重なる休憩はまとめる()
    {
        var t = VisibleTimeline.Build([Friday, Friday.AddDays(1)], Calendar, [], hide: false);
        Assert.Equal([(0, 9), (12, 12.75), (17.5, 48)], Hours(t));
    }

    [Fact]
    public void 始業前と終業後は分単位で塗りつぶす()
    {
        var calendar = new WorkCalendar([], [], new(8, 30), new(17, 45));
        var t = VisibleTimeline.Build([Friday], calendar, [], hide: true);
        Assert.Equal([(8, 8.5), (17.75, 18)], Hours(t, calendar: calendar));
    }

    [Fact]
    public void 月表示では行の日で稼働日かどうかを判定する()
    {
        var t = VisibleTimeline.Build([Friday], Calendar, [], hide: true);
        Assert.Equal([(9, 18)], Hours(t, TimeSpan.FromDays(1)));
        Assert.Equal([(12, 12.75), (17.5, 18)], Hours(t, TimeSpan.FromDays(3)));
    }
}
