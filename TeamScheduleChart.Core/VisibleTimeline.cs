namespace TeamScheduleChart.Core;

/// <summary>連続して表示する時間帯。</summary>
public sealed record TimelineSegment(DateTime Start, DateTime End)
{
    public TimeSpan Length => End - Start;
}

/// <summary>隠す日と時刻を省いた時間軸。1 時間単位で、表示する時間帯を決める。</summary>
public sealed class VisibleTimeline
{
    private VisibleTimeline(IReadOnlyList<TimelineSegment> segments, bool allDaysHidden)
    {
        Segments = segments;
        AllDaysHidden = allDaysHidden;
        Length = VisibleLength(Start, End);
        HiddenTimes = [.. segments.Zip(segments.Skip(1)).Where(x => x.First.End < x.Second.Start)
            .Select(x => (x.First.End, x.Second.Start))];
    }

    public IReadOnlyList<TimelineSegment> Segments { get; }

    public DateTime Start => Segments[0].Start;

    public DateTime End => Segments[^1].End;

    /// <summary><see cref="Start"/> から <see cref="End"/> までの間で、軸から省く時間帯。</summary>
    public IReadOnlyList<(DateTime Start, DateTime End)> HiddenTimes { get; }

    /// <summary>表示する時間の合計。</summary>
    public TimeSpan Length { get; }

    /// <summary>すべての日が隠す対象だったため、代わりに全日の稼働時間を出しているか。</summary>
    public bool AllDaysHidden { get; }

    /// <param name="keepAllDays">非稼働日で予定が無くても日を残す（日表示で、その日を指定して開いたとき）。</param>
    public static VisibleTimeline Build(
        IReadOnlyList<DateOnly> days, WorkCalendar calendar, IReadOnlyCollection<ScheduleEvent> events,
        bool hide, bool keepAllDays = false)
    {
        var shown = !hide || keepAllDays ? days : [.. days.Where(d => IsDayVisible(d, calendar, events))];
        var allHidden = shown.Count == 0;
        if (allHidden) shown = days;

        var segments = new List<TimelineSegment>();
        foreach (var day in shown)
        {
            var midnight = day.ToDateTime(TimeOnly.MinValue);
            int? runStart = null;
            for (var hour = 0; hour <= 24; hour++)
            {
                var visible = hour < 24 && (!hide || IsHourVisible(midnight, hour, calendar, events));
                if (visible)
                {
                    runStart ??= hour;
                }
                else if (runStart is { } start)
                {
                    segments.Add(new TimelineSegment(midnight.AddHours(start), midnight.AddHours(hour)));
                    runStart = null;
                }
            }
        }
        return new VisibleTimeline(segments, allHidden);
    }

    /// <summary>稼働日か、誰かの予定（終日を含む）がある日か。</summary>
    public static bool IsDayVisible(DateOnly day, WorkCalendar calendar, IReadOnlyCollection<ScheduleEvent> events)
    {
        if (!calendar.IsNonWorkingDay(day)) return true;
        var start = day.ToDateTime(TimeOnly.MinValue);
        return events.Any(e => e.Overlaps(start, start.AddDays(1)));
    }

    // 終日の予定は時刻を持たないので数えない。数えると深夜まで表示されてしまう
    private static bool IsHourVisible(
        DateTime midnight, int hour, WorkCalendar calendar, IReadOnlyCollection<ScheduleEvent> events)
    {
        if (hour >= calendar.FirstHour && hour < calendar.EndHour) return true;
        var start = midnight.AddHours(hour);
        return events.Any(e => !e.IsAllDay && e.Overlaps(start, start.AddHours(1)));
    }

    /// <summary>時間帯のうち、軸の上に見えている長さ。</summary>
    public TimeSpan VisibleLength(DateTime start, DateTime end) => Segments.Aggregate(TimeSpan.Zero, (sum, s) =>
    {
        var length = (end < s.End ? end : s.End) - (start > s.Start ? start : s.Start);
        return length > TimeSpan.Zero ? sum + length : sum;
    });

    /// <summary>ドラッグで時間を変えられるか。始まりと終わりの両方が軸の上に見えている必要がある。</summary>
    /// <param name="shift">軸の時刻に足すと実際の時刻になる差（月表示で使う）。</param>
    public bool CanDrag(ScheduleEvent e, TimeSpan shift) =>
        e.CanEdit && !e.IsAllDay && Contains(e.Start - shift)
        && (e.End == e.Start || Segments.Any(s => s.Start < e.End - shift && e.End - shift <= s.End));

    /// <summary>
    /// ドラッグの前後のバーの位置から、変更後の時間帯を求める。変わらなければ null。
    /// 予定とバーの長さが違うこと（長さ 0 の予定など）があるため、動いていない端には予定の時刻を使う。
    /// </summary>
    public static EventPeriod? Drop(ScheduleEvent e, EventPeriod before, EventPeriod after)
    {
        var start = after.Start == before.Start ? e.Start : after.Start;
        var end = after.End == before.End ? e.End
            : after.Start != before.Start ? start + (e.End - e.Start)
            : after.End;
        return end < start || (start == e.Start && end == e.End) ? null : new EventPeriod(false, start, end);
    }

    /// <summary>塗りつぶす範囲（稼働時間の外と休憩）。重なりと隣り合う範囲はまとめる。</summary>
    /// <param name="shift">軸の時刻に足すと実際の時刻になる差（月表示で使う）。</param>
    public IReadOnlyList<(DateTime Start, DateTime End)> NonWorkingRanges(WorkCalendar calendar, TimeSpan shift)
    {
        var ranges = new List<(DateTime Start, DateTime End)>();
        for (var midnight = Start.Date; midnight < End; midnight = midnight.AddDays(1))
        {
            var next = midnight.AddDays(1);
            if (calendar.IsNonWorkingDay(DateOnly.FromDateTime(midnight + shift)))
            {
                ranges.Add((midnight, next));
                continue;
            }
            ranges.Add((midnight, midnight + calendar.Start.ToTimeSpan()));
            ranges.AddRange(calendar.Breaks.Select(b => (midnight + b.Start.ToTimeSpan(), midnight + b.End.ToTimeSpan())));
            ranges.Add((midnight + calendar.End.ToTimeSpan(), next));
        }

        var result = new List<(DateTime Start, DateTime End)>();
        foreach (var r in ranges.OrderBy(r => r.Start))
        {
            var start = r.Start > Start ? r.Start : Start;
            var end = r.End < End ? r.End : End;
            if (start >= end) continue;
            if (result.Count > 0 && start <= result[^1].End)
            {
                if (end > result[^1].End) result[^1] = (result[^1].Start, end);
            }
            else result.Add((start, end));
        }
        return result;
    }

    /// <summary>その時刻が軸の上にあるか。</summary>
    public bool Contains(DateTime time) => Segments.Any(s => s.Start <= time && time < s.End);
}
