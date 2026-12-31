using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TeamScheduleChart.Core;

namespace TeamScheduleChart.ViewModels;

/// <summary>予定の詳細編集画面。新しい予定の追加にも使う。変更では、変えた項目だけを送る。編集できない予定は、読み取り専用で詳細を見せる。</summary>
public sealed partial class EventEditorViewModel : OperationViewModel
{
    private readonly ScheduleEvent _original;
    private readonly ScheduleService _service;
    private readonly bool _isNew;
    private DateTime? _lastStart;
    private (string Content, string Id)? _request;

    public EventEditorViewModel(EventBar bar, ScheduleService service, ICalendarClient client)
        : this(bar.Event, bar, service, client)
    {
    }

    /// <summary>新しい予定を、指定した時間帯で作り始める。</summary>
    public EventEditorViewModel(DateTime start, DateTime end, ScheduleService service, ICalendarClient client)
        : this(new ScheduleEvent { Id = "", Start = start, End = end, IsMine = true, IsOrganizer = true }, null, service, client)
    {
    }

    /// <param name="bar">元の予定。新しい予定なら null。</param>
    private EventEditorViewModel(ScheduleEvent e, EventBar? bar, ScheduleService service, ICalendarClient client)
    {
        _isNew = bar is null;
        _original = e;
        _service = service;
        IsReadOnly = !e.CanEdit;
        Details = IsReadOnly && bar is not null ? [.. CreateDetails(bar)] : [];
        Title = IsReadOnly ? e.DisplayTitle : e.Title ?? "";
        Body = e.Body ?? "";
        Location = e.Location ?? "";
        IsAllDay = e.IsAllDay;
        StartDate = e.Start.Date;
        // 終日の予定の終了は翌日 0:00 なので、最終日に直して示す
        EndDate = e.IsAllDay ? e.End.Date.AddDays(-1) : e.End.Date;
        StartTime = e.IsAllDay ? new(9, 0, 0) : ToMinute(e.Start);
        EndTime = e.IsAllDay ? new(10, 0, 0) : ToMinute(e.End);
        Attendees = [.. e.Attendees];
        Attendees.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Notice));
            OnPropertyChanged(nameof(AttendeesHeading));
            OnPropertyChanged(nameof(ExecuteText));
        };
        Search = new UserSearch(client, forCalendars: false, AddAttendee);
        _lastStart = Combine(StartDate, StartTime);
    }

    [ObservableProperty] public partial string Title { get; set; }
    [ObservableProperty] public partial string Body { get; set; }
    [ObservableProperty] public partial string Location { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTime))]
    public partial bool IsAllDay { get; set; }

    [ObservableProperty] public partial DateTime? StartDate { get; set; }
    [ObservableProperty] public partial TimeSpan? StartTime { get; set; }
    [ObservableProperty] public partial DateTime? EndDate { get; set; }
    [ObservableProperty] public partial TimeSpan? EndTime { get; set; }

    public ObservableCollection<Attendee> Attendees { get; }
    public UserSearch Search { get; }
    public bool HasTime => !IsAllDay;

    public bool IsReadOnly { get; }
    public bool IsEditable => !IsReadOnly;
    public bool IsBodyLocked => IsEditable && _original.IsOnlineMeeting;
    public bool IsBodyReadOnly => IsReadOnly || IsBodyLocked;
    public string WindowTitle => IsReadOnly ? "予定の詳細" : _isNew ? "予定の追加" : "予定の編集";
    public string ExecuteText => !_isNew ? "保存" : Attendees.Count > 0 ? "追加して招待を送る" : "追加";
    public string CloseText => IsReadOnly ? "閉じる" : "キャンセル";

    /// <summary>読み取り専用のときに並べる項目。値が無いものは含めない。</summary>
    public IReadOnlyList<EventDetail> Details { get; }

    public string AttendeesHeading => IsUndisclosed ? "参加者（不明）" : $"参加者（{Attendees.Count} 人）";

    /// <summary>参加者や内容を、相手の設定のために取得できていない予定か。</summary>
    private bool IsUndisclosed => !_original.IsDetailed || (_original.IsPrivate && _original.Title is null);

    private static IEnumerable<EventDetail> CreateDetails(EventBar bar)
    {
        yield return new("日時", bar.TimeText);
        if (bar.Location is { } location) yield return new("場所", location);
        if (bar.Organizer is { } organizer) yield return new("主催者", organizer);
        yield return new("状態", bar.StatusText);
        if (bar.ResponseText is { } response) yield return new("返事", response);
    }

    /// <summary>保存すると何が起きるかの知らせ。</summary>
    public string Notice
    {
        get
        {
            if (IsReadOnly)
            {
                return IsUndisclosed ? "相手の予定表の設定により、分かる範囲だけを表示しています。"
                    : _original is { IsMine: true, IsReadOnly: true } ? "予定を見るだけの接続のため、変更はできません。"
                    : _original.Kind == EventKind.Invited ? "主催者の予定表に書き込む権限を確認できないため、変更はできません。"
                    : "ほかのメンバーの予定のため、変更はできません。";
            }
            if (_isNew) return Attendees.Count > 0 ? "参加者へ招待が届きます。" : "自分の予定表に追加します。参加者を加えると、招待を送れます。";
            var parts = new List<string>();
            if (_original.IsRecurring) parts.Add("定期的な予定のうち、この 1 回だけを変更します。");
            if (_original.Kind == EventKind.Invited) parts.Add(OriginalNotice(_original));
            else if (_original.Attendees.Count > 0 || Attendees.Count > 0) parts.Add("保存すると、参加者へ通知が届きます。");
            return string.Join("", parts);
        }
    }

    /// <summary>招待された予定を変えるときの説明。</summary>
    public static string OriginalNotice(ScheduleEvent e) =>
        $"主催者（{e.Organizer}）の予定表にある元の予定を変更し、参加者へ通知が届きます。自分の予定表への反映は、少し遅れることがあります。";

    partial void OnStartDateChanged(DateTime? value) => MoveEnd();
    partial void OnStartTimeChanged(TimeSpan? value) => MoveEnd();

    /// <summary>開始を動かしたら、長さを保つように終了も動かす。</summary>
    private void MoveEnd()
    {
        // コンストラクターで値を入れている間は動かさない
        if (_lastStart is not { } last || Combine(StartDate, StartTime) is not { } start) return;
        _lastStart = start;
        if (Combine(EndDate, EndTime) is not { } end) return;
        end += start - last;
        EndDate = end.Date;
        EndTime = end.TimeOfDay;
    }

    [RelayCommand]
    private void RemoveAttendee(Attendee attendee) => Attendees.Remove(attendee);

    private string AddAttendee(UserInfo user)
    {
        if (Attendees.Any(a => string.Equals(a.Mail, user.Mail, StringComparison.OrdinalIgnoreCase)))
            return $"{user.DisplayName} は追加済みです。";
        // 主催者は参加者に含めない
        if (_original.Kind == EventKind.Invited
            ? string.Equals(user.Mail, _original.OrganizerMail, StringComparison.OrdinalIgnoreCase)
            : user.UserId == _service.MyUserId) return $"{user.DisplayName} は主催者です。";
        Attendees.Add(new Attendee(user.DisplayName, user.Mail));
        return $"{user.DisplayName} を追加しました。";
    }

    public override async Task<bool> ExecuteAsync()
    {
        if (CreateDraft() is not { } draft) return false;
        if (_isNew)
        {
            // 応答が届かずに失敗したときは、追加できていることがある。同じ内容の送り直しで二重にしない
            var content = JsonSerializer.Serialize(draft);
            if (_request?.Content != content) _request = (content, Guid.NewGuid().ToString());
            return await SendAsync(ct => _service.CreateAsync(draft, _request.Value.Id, ct));
        }
        var changes = EventChanges.Between(_original, draft);
        return changes.IsEmpty || await SendAsync(ct => _service.UpdateAsync(_original, changes, ct));
    }

    private EventDraft? CreateDraft()
    {
        Error = null;
        if (StartDate is not { } startDate || EndDate is not { } endDate)
        {
            Error = "開始日と終了日を入力してください。";
            return null;
        }
        DateTime start, end;
        if (IsAllDay)
        {
            (start, end) = (startDate.Date, endDate.Date.AddDays(1));
        }
        else if (Combine(StartDate, StartTime) is { } s && Combine(EndDate, EndTime) is { } e)
        {
            // 画面は分までなので、触っていない時刻の秒が落ちて変更とみなされないようにする
            start = SameMinute(s, _original.Start) ? _original.Start : s;
            end = SameMinute(e, _original.End) ? _original.End : e;
        }
        else
        {
            Error = "時刻は 0:00 から 23:59 の間で入力してください。";
            return null;
        }
        if (IsAllDay ? end <= start : end < start)
        {
            Error = "終了は開始より後にしてください。";
            return null;
        }
        return new EventDraft(Title.Trim() == (_original.Title ?? "").Trim() ? _original.Title ?? "" : Title.Trim(),
            Body, IsAllDay, start, end, [.. Attendees])
        {
            Location = Location.Trim() == (_original.Location ?? "").Trim() ? _original.Location ?? "" : Location.Trim(),
        };
    }

    private static bool SameMinute(DateTime a, DateTime b) => a == b.AddTicks(-(b.Ticks % TimeSpan.TicksPerMinute));

    private static TimeSpan ToMinute(DateTime time) => new(time.Hour, time.Minute, 0);

    private static DateTime? Combine(DateTime? date, TimeSpan? time) =>
        date is { } d && time is { Ticks: >= 0 and < TimeSpan.TicksPerDay } t ? d.Date + t : null;
}

/// <summary>読み取り専用で示す 1 項目。</summary>
public sealed record EventDetail(string Label, string Text);
