using System.Globalization;
using System.Text.Json;

namespace TeamScheduleChart.Core;

/// <summary>非稼働日と稼働時間。</summary>
public sealed class WorkCalendar
{
    private readonly HashSet<DateOnly> _holidays;
    private readonly HashSet<(int Year, int Month)> _registeredMonths;
    private readonly HashSet<DayOfWeek> _weekdays;

    public WorkCalendar(IEnumerable<DateOnly> holidays, IEnumerable<DayOfWeek> nonWorkingWeekdays, TimeOnly start, TimeOnly end)
    {
        _holidays = [.. holidays];
        _registeredMonths = [.. _holidays.Select(d => (d.Year, d.Month))];
        _weekdays = [.. nonWorkingWeekdays];
        Start = start;
        End = end;
    }

    public TimeOnly Start { get; }
    public TimeOnly End { get; }

    /// <summary>休憩。稼働時間の中にあり、短いので、隠さずに塗りつぶして示す。</summary>
    public IReadOnlyList<BreakTime> Breaks { get; init; } = [];

    /// <summary>稼働時間がかかる最初の時（0〜23）。</summary>
    public int FirstHour => Start.Hour;

    /// <summary>稼働時間がかかる最後の時の次（1〜24）。17:45 終業なら 18。</summary>
    public int EndHour => End.Minute > 0 || End.Second > 0 ? End.Hour + 1 : End.Hour;

    public bool HolidaysFromWorkManage { get; init; }
    public bool HoursFromWorkManage { get; init; }

    /// <summary>WorkManage のデータがあるのに読めなかったときの説明。</summary>
    public string? Warning { get; init; }

    /// <summary>
    /// 休日の登録がある月は登録に従い、1 件も無い月は曜日で決める。
    /// 登録が年末で途切れていても、翌月の土日を稼働日と誤らないためである。
    /// </summary>
    public bool IsNonWorkingDay(DateOnly day) =>
        _registeredMonths.Contains((day.Year, day.Month))
            ? _holidays.Contains(day)
            : _weekdays.Contains(day.DayOfWeek);
}

public interface IWorkCalendarProvider
{
    WorkCalendar Load(WorkSettings fallback);
}

/// <summary>WorkManage のデータを読み、無いものを本アプリの設定で補う。</summary>
/// <param name="dataPath">WorkManage のデータの置き場。WorkManage が無ければ null か空。</param>
public sealed class WorkManageCalendarProvider(string? dataPath) : IWorkCalendarProvider
{
    public WorkCalendar Load(WorkSettings fallback)
    {
        var warnings = new List<string>();
        var root = dataPath?.Trim();
        var hasData = !string.IsNullOrEmpty(root);
        var holidays = hasData ? ReadHolidays(Path.Combine(root!, "holidays"), warnings) : [];
        var hours = hasData ? ReadHours(Path.Combine(root!, "time.json"), warnings) : null;

        var own = fallback.WorkEnd > fallback.WorkStart ? fallback : new WorkSettings();
        return new WorkCalendar(
            holidays, fallback.NonWorkingWeekdays, hours?.Start ?? own.WorkStart, hours?.End ?? own.WorkEnd)
        {
            Breaks = hours?.Breaks ?? [.. own.Breaks.Where(b => b.End > b.Start)],
            HolidaysFromWorkManage = holidays.Count > 0,
            HoursFromWorkManage = hours is not null,
            Warning = warnings.Count == 0 ? null : string.Join(" ", warnings),
        };
    }

    private static HashSet<DateOnly> ReadHolidays(string directory, List<string> warnings)
    {
        var result = new HashSet<DateOnly>();
        try
        {
            if (!Directory.Exists(directory)) return result;
            foreach (var line in Directory.GetFiles(directory).SelectMany(File.ReadAllLines))
            {
                if (DateTime.TryParse(line, CultureInfo.GetCultureInfo("ja-JP"), DateTimeStyles.None, out var date))
                {
                    result.Add(DateOnly.FromDateTime(date));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add("WorkManage の休日を読めなかったため、本アプリの設定を使っています。");
            result.Clear();
        }
        return result;
    }

    private static (TimeOnly Start, TimeOnly End, IReadOnlyList<BreakTime> Breaks)? ReadHours(string file, List<string> warnings)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var data = JsonSerializer.Deserialize<TimeFile>(File.ReadAllText(file));
            if (data is null || data.StartTime < TimeSpan.Zero
                || data.RegularTime <= data.StartTime || data.RegularTime >= TimeSpan.FromDays(1))
            {
                return null;
            }
            var breaks = (data.BreakTimes?.Items ?? [])
                .Where(b => b.StartTime >= TimeSpan.Zero && b.EndTime > b.StartTime && b.EndTime < TimeSpan.FromDays(1))
                .Select(b => new BreakTime(TimeOnly.FromTimeSpan(b.StartTime), TimeOnly.FromTimeSpan(b.EndTime)));
            return (TimeOnly.FromTimeSpan(data.StartTime), TimeOnly.FromTimeSpan(data.RegularTime), [.. breaks]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            warnings.Add("WorkManage の始業・終業を読めなかったため、本アプリの設定を使っています。");
            return null;
        }
    }

    /// <summary>WorkManage の TimeSetting のうち、使う項目だけ。</summary>
    private sealed record TimeFile(TimeSpan StartTime, TimeSpan RegularTime, BreakList? BreakTimes);
    private sealed record BreakList(List<BreakItem>? Items);
    private sealed record BreakItem(TimeSpan StartTime, TimeSpan EndTime);
}
