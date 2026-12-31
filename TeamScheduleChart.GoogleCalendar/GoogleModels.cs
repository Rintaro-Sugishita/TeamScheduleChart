using System.Text.Json.Serialization;

namespace TeamScheduleChart.GoogleCalendar;

// Google Calendar API の応答のうち、使う項目だけを写したもの

internal sealed record CalendarInfo(string Id, string? Summary, string? SummaryOverride);
internal sealed record CalendarPage(IReadOnlyList<CalendarInfo>? Items, string? NextPageToken);

internal sealed record EventPage(IReadOnlyList<GoogleEvent>? Items, string? NextPageToken, string? AccessRole);

internal sealed record GoogleEvent(
    string Id, string? Status, string? Summary, string? Description, string? Location, GoogleTime Start, GoogleTime End,
    string? Transparency, string? Visibility, string? EventType, string? RecurringEventId, string? HangoutLink,
    GooglePerson? Organizer, IReadOnlyList<GooglePerson>? Attendees,
    [property: JsonPropertyName("iCalUID")] string? ICalUid);

/// <summary>終日なら Date、そうでなければ DateTime に入る。</summary>
internal sealed record GoogleTime(DateOnly? Date, DateTimeOffset? DateTime);

/// <param name="Self">予定が載っているカレンダーの持ち主か。</param>
internal sealed record GooglePerson(
    string? Email, string? DisplayName, bool Self, bool Organizer, bool Optional, bool Resource, string? ResponseStatus);

internal sealed record FreeBusyResponse(IReadOnlyDictionary<string, FreeBusyCalendar>? Calendars);
internal sealed record FreeBusyCalendar(IReadOnlyList<GoogleReason>? Errors, IReadOnlyList<BusyRange>? Busy);
internal sealed record BusyRange(DateTimeOffset Start, DateTimeOffset End);

internal sealed record GoogleErrorBody(GoogleError? Error);
internal sealed record GoogleError(string? Message, IReadOnlyList<GoogleReason>? Errors);
internal sealed record GoogleReason(string? Reason);
