namespace TeamScheduleChart.Core;

public enum BusyStatus
{
    Unknown,
    Free,
    Tentative,
    Busy,
    OutOfOffice,
    WorkingElsewhere,
}

public enum ResponseStatus
{
    None,
    NotResponded,
    Accepted,
    Tentative,
    Declined,
}

/// <summary>予定に対して許す操作を決める種類。</summary>
public enum EventKind
{
    /// <summary>ほかのメンバーの予定。何も操作できない。</summary>
    Others,

    /// <summary>自分だけの予定。</summary>
    Personal,

    /// <summary>自分が主催し、参加者がいる予定。</summary>
    Organized,

    /// <summary>自分が招待された予定。</summary>
    Invited,
}

public enum AttendeeRole
{
    Required,
    Optional,

    /// <summary>会議室や備品。</summary>
    Resource,
}

public sealed record Attendee(string Name, string Mail)
{
    public AttendeeRole Role { get; init; }
}

/// <summary>ほかの人の予定表にある予定の場所。</summary>
public sealed record EventOrigin(string Mailbox, string EventId);

/// <summary>
/// 予定 1 件。
/// <see cref="ICalendarClient"/> は時刻を UTC で返し、<see cref="ScheduleService"/> が PC の時刻に直す。
/// 終日の予定は日付だけに意味があり、変換しない（終了は最終日の翌日 0:00）。
/// </summary>
public sealed record ScheduleEvent
{
    public required string Id { get; init; }
    public required DateTime Start { get; init; }
    public required DateTime End { get; init; }
    public bool IsAllDay { get; init; }
    public string? Title { get; init; }
    public string? Location { get; init; }
    public string? Body { get; init; }

    /// <summary>参加者。主催者は含まない。</summary>
    public IReadOnlyList<Attendee> Attendees { get; init; } = [];

    public string? Organizer { get; init; }
    public string? OrganizerMail { get; init; }

    /// <summary>誰の予定表に載っていても同じになる番号。分からなければ null。</summary>
    public string? SharedId { get; init; }

    /// <summary>招待された予定の、主催者の予定表にある元の予定。それを変える権限があるときだけ入る。</summary>
    public EventOrigin? Original { get; init; }

    public bool IsOrganizer { get; init; }
    public ResponseStatus Response { get; init; }
    public bool IsOnlineMeeting { get; init; }

    /// <summary>定期的な予定のうちの 1 回か。</summary>
    public bool IsRecurring { get; init; }

    /// <summary>自分の予定表の予定か。<see cref="ScheduleService"/> が決める。</summary>
    public bool IsMine { get; init; }

    /// <summary>変更する権限の無い接続で得た予定か。<see cref="ScheduleService"/> が決める。</summary>
    public bool IsReadOnly { get; init; }

    public bool IsPrivate { get; init; }
    public BusyStatus Status { get; init; } = BusyStatus.Busy;

    /// <summary>詳細取得で得た予定か。false は空き時間取得で、参加者と内容は分からない。</summary>
    public bool IsDetailed { get; init; } = true;

    public string DisplayTitle =>
        !string.IsNullOrWhiteSpace(Title) ? Title
        : IsPrivate ? "非公開の予定"
        : IsDetailed ? "（件名なし）"
        : "予定あり";

    public EventKind Kind =>
        !IsMine ? EventKind.Others
        : !IsOrganizer ? EventKind.Invited
        : Attendees.Count > 0 ? EventKind.Organized
        : EventKind.Personal;

    public bool CanRespond => !IsReadOnly && Kind == EventKind.Invited;

    /// <summary>
    /// 招待された予定は、主催者の予定表にある元の予定を変えられるときだけ許す。
    /// 自分の予定表のものを変えても、ほかの参加者には反映されずにずれてしまう。
    /// </summary>
    public bool CanEdit => !IsReadOnly && (Kind is EventKind.Personal or EventKind.Organized
        || (Kind == EventKind.Invited && Original is not null));

    public bool CanDelete => !IsReadOnly && Kind != EventKind.Others;

    /// <summary>期間 [from, to) にかかるか。長さ 0 の予定は開始時刻で判定する。</summary>
    public bool Overlaps(DateTime from, DateTime to) => Start < to && (End > from || Start >= from);
}
