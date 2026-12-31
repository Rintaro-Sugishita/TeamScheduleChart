namespace TeamScheduleChart.Core.Tests;

public class DragAndMonthTests
{
    private static readonly DateOnly Fri = new(2026, 12, 18);
    private static readonly DateOnly Mon = new(2026, 12, 21);
    private static readonly WorkCalendar Calendar = new([], [DayOfWeek.Saturday, DayOfWeek.Sunday], new(9, 0), new(18, 0));

    private static DateTime At(DateOnly day, double hour) => day.ToDateTime(TimeOnly.MinValue).AddHours(hour);

    private static ScheduleEvent Mine(DateOnly day, double start, double hours) => new()
    {
        Id = "e", Start = At(day, start), End = At(day, start + hours), IsMine = true, IsOrganizer = true,
    };

    // 金曜は 9〜18 時と 22 時台、続けて月曜の 9〜18 時が並ぶ軸
    private static readonly ScheduleEvent Night = Mine(Fri, 22, 1);
    private static readonly VisibleTimeline Axis =
        VisibleTimeline.Build([.. Enumerable.Range(0, 4).Select(Fri.AddDays)], Calendar, [Night], hide: true);

    private static EventPeriod Bar(DateOnly day, double start, double hours) => new(false, At(day, start), At(day, start + hours));

    [Fact]
    public void 移動は予定の長さを保つ()
    {
        Assert.Equal(Bar(Fri, 22, 1), VisibleTimeline.Drop(Mine(Fri, 17, 1), Bar(Fri, 17, 1), Bar(Fri, 22, 1)));
        // 長さ 0 の予定は 15 分の幅で描いている
        Assert.Equal(Bar(Mon, 9, 0), VisibleTimeline.Drop(Mine(Fri, 17, 0), Bar(Fri, 17, 0.25), Bar(Mon, 9, 0.25)));
    }

    [Fact]
    public void 端を動かすと片方の時刻だけが変わる()
    {
        var e = Mine(Fri, 10, 1);
        var before = Bar(Fri, 10, 1);
        Assert.Equal(Bar(Fri, 9.5, 1.5), VisibleTimeline.Drop(e, before, Bar(Fri, 9.5, 1.5)));
        Assert.Equal(Bar(Fri, 10, 2), VisibleTimeline.Drop(e, before, Bar(Fri, 10, 2)));
        Assert.Null(VisibleTimeline.Drop(e, before, before));
    }

    [Fact]
    public void ドラッグできるのは両端が見えている自分の予定だけ()
    {
        Assert.True(Axis.CanDrag(Night, TimeSpan.Zero));
        Assert.True(Axis.CanDrag(Mine(Fri, 17, 1), TimeSpan.Zero));
        Assert.True(Axis.CanDrag(Mine(Mon, 9, 1), TimeSpan.Zero));
        Assert.False(Axis.CanDrag(Night with { IsMine = false }, TimeSpan.Zero));
        Assert.False(Axis.CanDrag(Night with { IsOrganizer = false }, TimeSpan.Zero));
        Assert.False(Axis.CanDrag(Night with { IsAllDay = true }, TimeSpan.Zero));
        Assert.False(Axis.CanDrag(Mine(Fri.AddDays(-1), 16, 24), TimeSpan.Zero));
        Assert.False(Axis.CanDrag(Mine(Mon, 16, 24), TimeSpan.Zero));
    }

    private static MonthGrid Month(bool hide, params ScheduleEvent[] events) =>
        MonthGrid.Build([.. Enumerable.Range(0, 31).Select(new DateOnly(2026, 12, 1).AddDays)], Calendar, events, hide);

    [Fact]
    public void 月表示は予定のない休日の行と_どの日にも予定のない時刻を省く()
    {
        var sat = Fri.AddDays(1);
        var grid = Month(true, Mine(sat, 10, 1), Mine(Mon, 20, 1.5));
        Assert.Equal(24, grid.Days.Count);
        Assert.Contains(sat, grid.Days);
        Assert.Equal([(9, 18), (20, 22)], grid.Timeline.Segments.Select(s => (s.Start.Hour, s.End.Hour)));

        var all = Month(false);
        Assert.Equal(31, all.Days.Count);
        Assert.Equal(TimeSpan.FromDays(1), all.Timeline.Length);
    }

    [Fact]
    public void 終日の予定は時刻を広げない()
    {
        var e = Mine(Fri.AddDays(1), 0, 24) with { IsAllDay = true };
        var grid = Month(true, e);
        Assert.Contains(Fri.AddDays(1), grid.Days);
        Assert.Equal(TimeSpan.FromHours(9), grid.Timeline.Length);
    }

    [Fact]
    public void 日をまたぐ予定は日ごとに分ける()
    {
        var e = Mine(Fri, 23, 3);
        var grid = Month(false, e);
        var r = grid.Reference;
        Assert.Equal(new EventPeriod(false, At(r, 23), At(r, 24)), grid.Slice(e, Fri));
        Assert.Equal(new EventPeriod(false, At(r, 0), At(r, 2)), grid.Slice(e, Fri.AddDays(1)));
        Assert.Null(grid.Slice(e, Fri.AddDays(2)));
        Assert.False(grid.Timeline.CanDrag(e, grid.ShiftOf(Fri)));
    }

    [Fact]
    public void 月表示のドラッグはその日の時刻になる()
    {
        var e = Mine(Fri, 10, 1);
        var grid = Month(true, e);
        var shift = grid.ShiftOf(Fri);
        var slice = grid.Slice(e, Fri)!;
        Assert.True(grid.Timeline.CanDrag(e, shift));

        // 行（日）を移すと、軸の時刻が同じでも日付が変わる
        EventPeriod At(TimeSpan shiftOfRow, double hours) => new(false, slice.Start.AddHours(hours) + shiftOfRow, slice.End.AddHours(hours) + shiftOfRow);
        Assert.Equal(Bar(Fri, 13, 1), VisibleTimeline.Drop(e, At(shift, 0), At(shift, 3)));
        Assert.Equal(Bar(Mon, 10, 1), VisibleTimeline.Drop(e, At(shift, 0), At(grid.ShiftOf(Mon), 0)));
        Assert.Equal(Bar(Mon, 12, 1), VisibleTimeline.Drop(e, At(shift, 0), At(grid.ShiftOf(Mon), 2)));
    }
}
