using System.Text.RegularExpressions;
using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Evaluation;
using TeamScheduleChart.Core;
using CoreAttendee = TeamScheduleChart.Core.Attendee;

namespace TeamScheduleChart.Ics;

/// <summary>.ics ファイル 1 つ分の予定。</summary>
public sealed partial class CalendarFile
{
    private readonly Calendar _calendar;
    private readonly TimeZoneInfo _zone;

    // Ical.Net は、同じ予定表を複数のスレッドから展開できるとは約束していない
    private readonly Lock _lock = new();

    private CalendarFile(Calendar calendar, TimeZoneInfo zone) => (_calendar, _zone) = (calendar, zone);

    /// <summary>予定表の名前。書かれていなければ null。</summary>
    public string? Name => NullIfEmpty(_calendar.Properties["X-WR-CALNAME"]?.Value as string);

    /// <param name="zone">タイムゾーンの書かれていない時刻に使うタイムゾーン。</param>
    public static CalendarFile Parse(string text, TimeZoneInfo zone)
    {
        if (!text.Contains("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
        {
            throw new FormatException("この URL の内容は iCalendar の予定ではありませんでした。予定表のページではなく、「iCal」「ICS」形式の URL を入力してください。");
        }
        try
        {
            var calendar = Calendar.Load(ReplaceTimeZones(FoldedLine().Replace(text, ""), zone));
            return new CalendarFile(calendar ?? throw new FormatException("予定表が空でした。"), zone);
        }
        catch (Exception ex) when (ex is not FormatException)
        {
            throw new FormatException($"iCalendar の予定を読み取れませんでした。{ex.Message}", ex);
        }
    }

    /// <summary>期間にかかる予定を、繰り返しを 1 回ごとに分けて返す。</summary>
    public IReadOnlyList<ScheduleEvent> GetEvents(DateTime startUtc, DateTime endUtc, CancellationToken ct)
    {
        // 終日の予定はタイムゾーンを持たないので、時差のぶん広げて探し、後で絞る
        var from = new CalDateTime(DateTime.SpecifyKind(startUtc.AddDays(-1), DateTimeKind.Utc));
        var to = new CalDateTime(DateTime.SpecifyKind(endUtc.AddDays(1), DateTimeKind.Utc));
        // 決して当てはまらない繰り返しの規則で、終わらなくなるのを防ぐ
        var options = new EvaluationOptions { MaxUnmatchedIncrementsLimit = 10_000 };
        var (startLocal, endLocal) = (ToLocal(startUtc), ToLocal(endUtc));
        var events = new List<ScheduleEvent>();
        lock (_lock)
        {
            foreach (var occurrence in _calendar.GetOccurrences<CalendarEvent>(from, options).TakeWhileBefore(to))
            {
                ct.ThrowIfCancellationRequested();
                if (occurrence.Source is not CalendarEvent source || source.Status == "CANCELLED") continue;
                var e = ToEvent(source, occurrence.Period);
                if (e.IsAllDay ? e.Overlaps(startLocal, endLocal) : e.Overlaps(startUtc, endUtc)) events.Add(e);
            }
        }
        return events;
    }

    private ScheduleEvent ToEvent(CalendarEvent e, Period period)
    {
        var isAllDay = !period.StartTime.HasTime;
        var start = ToTime(period.StartTime);
        var end = period.EffectiveEndTime is { } last ? ToTime(last) : isAllDay ? start.AddDays(1) : start;
        return new ScheduleEvent
        {
            Id = $"{e.Uid}|{start:O}",
            Start = start,
            End = end,
            IsAllDay = isAllDay,
            Title = e.Summary,
            Location = NullIfEmpty(e.Location),
            Body = NullIfEmpty(e.Description?.Trim()),
            Attendees = [.. e.Attendees.Where(a => a.Value is not null && a.Value != e.Organizer?.Value).Select(ToAttendee)],
            Organizer = NullIfEmpty(e.Organizer?.CommonName) ?? MailOf(e.Organizer?.Value),
            OrganizerMail = MailOf(e.Organizer?.Value),
            SharedId = e.Uid,
            // 誰の予定表かは書かれておらず、自分が招待されたのかは分からない
            IsOrganizer = true,
            IsRecurring = e.RecurrenceRule is not null || e.RecurrenceDates.GetAllDates().Any() || e.RecurrenceIdentifier is not null,
            IsPrivate = e.Class is "PRIVATE" or "CONFIDENTIAL",
            Status = ToStatus(e),
        };
    }

    // 外出などの区別は規格に無い。Outlook は独自の項目に書く
    private static BusyStatus ToStatus(CalendarEvent e) => (e.Properties["X-MICROSOFT-CDO-BUSYSTATUS"]?.Value as string)?.ToUpperInvariant() switch
    {
        "OOF" => BusyStatus.OutOfOffice,
        "WORKINGELSEWHERE" => BusyStatus.WorkingElsewhere,
        "TENTATIVE" => BusyStatus.Tentative,
        "FREE" => BusyStatus.Free,
        _ => e.Transparency == TransparencyType.Transparent ? BusyStatus.Free
            : e.Status == "TENTATIVE" ? BusyStatus.Tentative
            : BusyStatus.Busy,
    };

    private static CoreAttendee ToAttendee(Ical.Net.DataTypes.Attendee attendee)
    {
        var mail = MailOf(attendee.Value) ?? "";
        return new CoreAttendee(NullIfEmpty(attendee.CommonName) ?? mail, mail)
        {
            Role = attendee.Type is "ROOM" or "RESOURCE" ? AttendeeRole.Resource
                : attendee.Role == "OPT-PARTICIPANT" ? AttendeeRole.Optional
                : AttendeeRole.Required,
        };
    }

    private static string? MailOf(Uri? address) =>
        address?.Scheme == "mailto" ? NullIfEmpty(Uri.UnescapeDataString(address.AbsoluteUri["mailto:".Length..])) : null;

    /// <summary>終日なら日付のまま、そうでなければ UTC にする。</summary>
    private DateTime ToTime(CalDateTime time) =>
        !time.HasTime ? time.Value.Date
        : time.IsFloating ? ToUtc(time.Value)
        : time.AsUtc;

    private DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), _zone);

    private DateTime ToUtc(DateTime local)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        // 夏時間の始まりで飛ばされた時刻は、1 時間後とみなす
        return TimeZoneInfo.ConvertTimeToUtc(_zone.IsInvalidTime(local) ? local.AddHours(1) : local, _zone);
    }

    /// <summary>
    /// タイムゾーンの名前を、広く使われる IANA の名前にそろえる。Outlook は「(UTC+09:00) 大阪、札幌、東京」のような
    /// 独自の名前で書くことがあり、そのままでは時刻が決まらない。知らない名前は、一緒に書かれた時差から決める。
    /// </summary>
    private static string ReplaceTimeZones(string text, TimeZoneInfo zone)
    {
        var blocks = ZoneBlock().Matches(text)
            .GroupBy(m => m.Groups["id"].Value.Trim())
            .ToDictionary(g => g.Key, g => g.First().Value);
        // VTIMEZONE の中の TZID は残しても害は無い。予定の時刻に付いた名前だけを替える
        return ZoneParameter().Replace(text, m =>
        {
            var id = m.Groups["id"].Value.Trim('"');
            return $";TZID={ToIana(id, blocks.GetValueOrDefault(id), zone)}";
        });
    }

    private static string ToIana(string id, string? block, TimeZoneInfo zone)
    {
        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana)) return iana;
        if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var known) && known.HasIanaId) return id;

        var found = zone;
        if (block is not null && StandardOffset().Match(block) is { Success: true } m)
        {
            var offset = new TimeSpan(int.Parse(m.Groups["h"].Value), int.Parse(m.Groups["m"].Value), 0) * (m.Groups["sign"].Value == "-" ? -1 : 1);
            var hasSummerTime = block.Contains("BEGIN:DAYLIGHT", StringComparison.Ordinal);
            // 時差と夏時間の有無が同じ所のうち、PC と同じ所があればそれを選ぶ
            found = TimeZoneInfo.GetSystemTimeZones().Prepend(zone)
                .FirstOrDefault(z => z.BaseUtcOffset == offset && z.SupportsDaylightSavingTime == hasSummerTime) ?? zone;
        }
        return found.HasIanaId ? found.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(found.Id, out var converted) ? converted : "UTC";
    }

    private static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    // 長い行は、改行と空白 1 つで折り返してある
    [GeneratedRegex(@"\r?\n[ \t]")]
    private static partial Regex FoldedLine();

    [GeneratedRegex(@"BEGIN:VTIMEZONE.*?^TZID[^:\r\n]*:(?<id>[^\r\n]*).*?END:VTIMEZONE", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex ZoneBlock();

    [GeneratedRegex(@"BEGIN:STANDARD.*?TZOFFSETTO:(?<sign>[+-])(?<h>\d\d)(?<m>\d\d)", RegexOptions.Singleline)]
    private static partial Regex StandardOffset();

    [GeneratedRegex(@"(?<=^(DTSTART|DTEND|RECURRENCE-ID|EXDATE|RDATE)[^:\r\n]*);TZID=(?<id>""[^""\r\n]*""|[^;:\r\n]*)", RegexOptions.Multiline)]
    private static partial Regex ZoneParameter();
}
