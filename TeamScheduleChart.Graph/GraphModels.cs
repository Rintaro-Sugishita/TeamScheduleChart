using System.Text.Json.Serialization;

namespace TeamScheduleChart.Graph;

// Microsoft Graph の応答のうち、使う項目だけを写したもの

internal sealed record GraphPage<T>(IReadOnlyList<T> Value, [property: JsonPropertyName("@odata.nextLink")] string? NextLink);

internal sealed record GraphUser(string Id, string? DisplayName, string? Mail, string? UserPrincipalName);

internal sealed record GraphEvent(
    string Id, string? Subject, GraphBody? Body, GraphTime Start, GraphTime End, bool IsAllDay, GraphLocation? Location,
    IReadOnlyList<GraphAttendee>? Attendees, GraphRecipient? Organizer, bool IsOrganizer, GraphResponse? ResponseStatus,
    bool IsOnlineMeeting, string? Type, string? Sensitivity, string? ShowAs, string? ICalUId);

internal sealed record GraphEventId(string Id, string? ICalUId);
internal sealed record GraphCalendar(bool? CanEdit);
internal sealed record GraphCalendarItem(string Id, string? Name, bool? IsDefaultCalendar);

internal sealed record GraphBody(string? Content);
internal sealed record GraphTime(string DateTime, string? TimeZone);
internal sealed record GraphLocation(string? DisplayName);
internal sealed record GraphMail(string? Name, string? Address);
internal sealed record GraphRecipient(GraphMail? EmailAddress);
internal sealed record GraphAttendee(string? Type, GraphMail? EmailAddress);
internal sealed record GraphResponse(string? Response);

internal sealed record GraphSchedule(IReadOnlyList<GraphScheduleItem>? ScheduleItems, GraphScheduleError? Error);
internal sealed record GraphScheduleItem(
    GraphTime Start, GraphTime End, string? Subject, string? Location, bool? IsPrivate, string? Status);
internal sealed record GraphScheduleError(string? Message, string? ResponseCode);

internal sealed record GraphErrorBody(GraphError? Error);
internal sealed record GraphError(string? Code, string? Message);
