namespace TeamScheduleChart.Core;

/// <summary>
/// 月表示の行と時間軸。1 行が 1 日で、全日が 1 つの時間軸を共有する。
/// 軸は <see cref="Reference"/> の 1 日で表すので、各日の時刻はその日へずらして置く。
/// </summary>
public sealed class MonthGrid
{
    private MonthGrid(DateOnly reference, IReadOnlyList<DateOnly> days, VisibleTimeline timeline)
    {
        Reference = reference;
        Days = days;
        Timeline = timeline;
    }

    public DateOnly Reference { get; }

    /// <summary>表示する日。</summary>
    public IReadOnlyList<DateOnly> Days { get; }

    public VisibleTimeline Timeline { get; }

    public static MonthGrid Build(IReadOnlyList<DateOnly> days, WorkCalendar calendar, IReadOnlyCollection<ScheduleEvent> events, bool hide)
    {
        var reference = days[0];
        IReadOnlyList<DateOnly> shown = hide ? [.. days.Where(d => VisibleTimeline.IsDayVisible(d, calendar, events))] : days;
        if (shown.Count == 0) shown = days;

        // 軸は全日で共有するので、どの日にも予定がない時刻だけが省かれるよう、全日の予定を 1 日に重ねる
        var overlaid = shown.SelectMany(d => events.Where(e => !e.IsAllDay).Select(e => Slice(e, d, reference)))
            .OfType<EventPeriod>()
            .Select(p => new ScheduleEvent { Id = "", Start = p.Start, End = p.End })
            .ToList();
        return new MonthGrid(reference, shown, VisibleTimeline.Build([reference], calendar, overlaid, hide, keepAllDays: true));
    }

    /// <summary>軸の時刻に足すと、その日の実際の時刻になる差。</summary>
    public TimeSpan ShiftOf(DateOnly day) => TimeSpan.FromDays(day.DayNumber - Reference.DayNumber);

    /// <summary>予定のうちその日にかかる部分を、軸の 1 日に移したもの。かからなければ null。</summary>
    public EventPeriod? Slice(ScheduleEvent e, DateOnly day) => Slice(e, day, Reference);

    private static EventPeriod? Slice(ScheduleEvent e, DateOnly day, DateOnly reference)
    {
        var from = day.ToDateTime(TimeOnly.MinValue);
        var to = from.AddDays(1);
        if (!e.Overlaps(from, to)) return null;
        var shift = TimeSpan.FromDays(day.DayNumber - reference.DayNumber);
        return new EventPeriod(e.IsAllDay, (e.Start > from ? e.Start : from) - shift, (e.End < to ? e.End : to) - shift);
    }
}
