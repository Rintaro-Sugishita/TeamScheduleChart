namespace TeamScheduleChart.Core;

/// <summary>編集画面の入力。時刻は PC の時刻で、終日なら End は最終日の翌日 0:00。</summary>
public sealed record EventDraft(
    string Title, string Body, bool IsAllDay, DateTime Start, DateTime End, IReadOnlyList<Attendee> Attendees)
{
    /// <summary>場所。null なら元のままにする。</summary>
    public string? Location { get; init; }
}

public sealed record EventPeriod(bool IsAllDay, DateTime Start, DateTime End);

/// <summary>予定の変更。null の項目は変えないので、送らない。</summary>
public sealed record EventChanges
{
    public string? Title { get; init; }
    public string? Body { get; init; }
    public string? Location { get; init; }

    /// <summary>時刻の扱いは <see cref="ScheduleEvent"/> と同じ（クライアントには UTC で渡す）。</summary>
    public EventPeriod? Period { get; init; }

    public IReadOnlyList<Attendee>? Attendees { get; init; }

    public bool IsEmpty => Title is null && Body is null && Location is null && Period is null && Attendees is null;

    /// <summary>元の予定と違う項目だけを取り出す。</summary>
    public static EventChanges Between(ScheduleEvent original, EventDraft draft)
    {
        var period = new EventPeriod(draft.IsAllDay, draft.Start, draft.End);
        var sameAttendees = original.Attendees.Select(a => a.Mail).ToHashSet(StringComparer.OrdinalIgnoreCase)
            .SetEquals(draft.Attendees.Select(a => a.Mail));
        return new EventChanges
        {
            Title = draft.Title == (original.Title ?? "") ? null : draft.Title,
            // オンライン会議の本文には参加情報が入っており、書き換えると消えてしまう
            Body = original.IsOnlineMeeting || Lines(draft.Body) == Lines(original.Body ?? "") ? null : draft.Body,
            Location = draft.Location == (original.Location ?? "") ? null : draft.Location,
            Period = period == new EventPeriod(original.IsAllDay, original.Start, original.End) ? null : period,
            Attendees = sameAttendees ? null : draft.Attendees,
        };
    }

    // 入力欄は改行を CRLF に変えるので、改行の違いは変更とみなさない
    private static string Lines(string text) => text.ReplaceLineEndings("\n");
}
