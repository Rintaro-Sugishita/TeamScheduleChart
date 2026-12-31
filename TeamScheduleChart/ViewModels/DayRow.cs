using TeamScheduleChart.Core;

namespace TeamScheduleChart.ViewModels;

/// <summary>月表示の 1 行（1 日）。</summary>
public sealed class DayRow(DateOnly day, bool isHoliday, bool startsWeek, IReadOnlyList<EventBar> bars) : IChartRow
{
    public DateOnly Day => day;
    public string Text => $"{day:%d}";
    public string Weekday => $"{day:ddd}";
    public bool IsToday => day == DateOnly.FromDateTime(DateTime.Today);
    public bool IsHoliday => isHoliday;

    /// <summary>前の行と週が変わるか。休日の行を省くと、週の切れ目が分かりにくくなるため示す。</summary>
    public bool StartsWeek => startsWeek;

    public IReadOnlyList<EventBar> Bars => bars;
}
