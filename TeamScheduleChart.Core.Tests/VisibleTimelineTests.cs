namespace TeamScheduleChart.Core.Tests;

public class VisibleTimelineTests
{
    private static readonly DateOnly Fri = new(2026, 12, 18);
    private static readonly WorkCalendar Calendar = new([], [DayOfWeek.Saturday, DayOfWeek.Sunday], new(9, 0), new(17, 45));

    private static ScheduleEvent Event(DateOnly day, double start, double hours) => new()
    {
        Id = Guid.NewGuid().ToString(),
        Start = day.ToDateTime(TimeOnly.MinValue).AddHours(start),
        End = day.ToDateTime(TimeOnly.MinValue).AddHours(start + hours),
    };

    private static List<(DateTime, DateTime)> Segments(int days, bool hide, params ScheduleEvent[] events) =>
        [.. VisibleTimeline.Build([.. Enumerable.Range(0, days).Select(Fri.AddDays)], Calendar, events, hide)
            .Segments.Select(s => (s.Start, s.End))];

    private static DateTime At(DateOnly day, int hour) => day.ToDateTime(TimeOnly.MinValue).AddHours(hour);

    [Fact]
    public void 予定のない休日と稼働時間外を隠す() =>
        Assert.Equal([(At(Fri, 9), At(Fri, 18)), (At(Fri.AddDays(3), 9), At(Fri.AddDays(3), 18))], Segments(4, true));

    [Fact]
    public void 夜の予定は間の時刻を省いて出す() =>
        Assert.Equal([(At(Fri, 9), At(Fri, 18)), (At(Fri, 22), At(Fri, 23))], Segments(1, true, Event(Fri, 22.25, 0.5)));

    [Fact]
    public void 予定のある休日は稼働時間とともに出す()
    {
        var sat = Fri.AddDays(1);
        Assert.Equal([(At(Fri, 9), At(Fri, 18)), (At(sat, 7), At(sat, 18))], Segments(3, true, Event(sat, 7, 2)));
    }

    [Fact]
    public void 終日の予定は日を出すが時刻は広げない()
    {
        var sat = Fri.AddDays(1);
        var e = Event(sat, 0, 24) with { IsAllDay = true };
        Assert.Equal([(At(Fri, 9), At(Fri, 18)), (At(sat, 9), At(sat, 18))], Segments(3, true, e));
    }

    [Fact]
    public void 隠さないときは全日を連続して出す() =>
        Assert.Equal([(At(Fri, 0), At(Fri, 24)), (At(Fri.AddDays(1), 0), At(Fri.AddDays(1), 24))], Segments(2, false));

    [Fact]
    public void すべて休日なら全日の稼働時間を出す()
    {
        var t = VisibleTimeline.Build([Fri.AddDays(1), Fri.AddDays(2)], Calendar, [], hide: true);
        Assert.True(t.AllDaysHidden);
        Assert.Equal(2, t.Segments.Count);
    }

    [Fact]
    public void 省く時間帯と見えている長さを求める()
    {
        var mon = Fri.AddDays(3);
        var t = VisibleTimeline.Build([Fri, mon], Calendar, [Event(Fri, 22, 1)], hide: true);
        Assert.Equal((At(Fri, 9), At(mon, 18)), (t.Start, t.End));
        Assert.Equal([(At(Fri, 18), At(Fri, 22)), (At(Fri, 23), At(mon, 9))], t.HiddenTimes);
        Assert.Equal(TimeSpan.FromHours(19), t.Length);
        Assert.Equal(TimeSpan.FromHours(2), t.VisibleLength(At(Fri, 17), At(mon, 0)));
        Assert.Equal(TimeSpan.Zero, t.VisibleLength(At(Fri, 18), At(Fri, 22)));
        Assert.Equal(TimeSpan.FromHours(1), t.VisibleLength(At(mon, 17), At(mon, 24)));
        Assert.False(t.Contains(At(Fri, 20)));
    }

    [Fact]
    public void 続いた日の間は省かない() =>
        Assert.Empty(VisibleTimeline.Build([Fri, Fri.AddDays(1)], Calendar, [], hide: false).HiddenTimes);

    [Fact]
    public void 長さゼロの予定がある時刻も出す() =>
        Assert.Equal([(At(Fri, 9), At(Fri, 18)), (At(Fri, 20), At(Fri, 21))], Segments(1, true, Event(Fri, 20, 0)));
}
