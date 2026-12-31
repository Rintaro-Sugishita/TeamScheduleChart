using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TeamScheduleChart.Core;

namespace TeamScheduleChart.ViewModels;

/// <summary>予定の詳細編集画面。変更した項目だけを送る。編集できない予定は、読み取り専用で詳細を見せる。</summary>
public sealed partial class EventEditorViewModel : OperationViewModel
{
    private readonly ScheduleEvent _original;
    private readonly ScheduleService _service;
    private DateTime? _lastStart;

    public EventEditorViewModel(EventBar bar, ScheduleService service, ICalendarClient client)
    {
        var e = bar.Event;
        _original = e;
        _service = service;
        IsReadOnly = !e.CanEdit;
        Details = IsReadOnly ? [.. CreateDetails(bar)] : [];
        Title = IsReadOnly ? e.DisplayTitle : e.Title ?? "";
        Body = e.Body ?? "";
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
        };
        Search = new UserSearch(client, AddAttendee);
        _lastStart = Combine(StartDate, StartTime);
    }

    [ObservableProperty] public partial string Title { get; set; }
    [ObservableProperty] public partial string Body { get; set; }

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
    public string WindowTitle => IsReadOnly ? "予定の詳細" : "予定の編集";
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
                    : _original.Kind == EventKind.Invited ? "招待された予定のため、変更できるのは主催者だけです。"
                    : _original.IsMine ? "読み取り専用で接続しているため、変更はできません。"
                    : "ほかのメンバーの予定のため、変更はできません。";
            }
            var parts = new List<string>();
            if (_original.IsRecurring) parts.Add("定期的な予定のうち、この 1 回だけを変更します。");
            if (_original.Attendees.Count > 0 || Attendees.Count > 0) parts.Add("保存すると、参加者へ通知が届きます。");
            return string.Join("", parts);
        }
    }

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
        // 編集できるのは自分が主催する予定だけで、主催者は参加者に含めない
        if (user.UserId == _service.MyUserId) return $"{user.DisplayName} は主催者です。";
        Attendees.Add(new Attendee(user.DisplayName, user.Mail));
        return $"{user.DisplayName} を追加しました。";
    }

    public override async Task<bool> ExecuteAsync()
    {
        if (CreateDraft() is not { } draft) return false;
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
            Body, IsAllDay, start, end, [.. Attendees]);
    }

    private static bool SameMinute(DateTime a, DateTime b) => a == b.AddTicks(-(b.Ticks % TimeSpan.TicksPerMinute));

    private static TimeSpan ToMinute(DateTime time) => new(time.Hour, time.Minute, 0);

    private static DateTime? Combine(DateTime? date, TimeSpan? time) =>
        date is { } d && time is { Ticks: >= 0 and < TimeSpan.TicksPerDay } t ? d.Date + t : null;
}

/// <summary>読み取り専用で示す 1 項目。</summary>
public sealed record EventDetail(string Label, string Text);
