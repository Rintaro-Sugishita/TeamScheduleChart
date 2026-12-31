using System.Collections.Concurrent;
using TeamScheduleChart.Core;

namespace TeamScheduleChart.Stub;

/// <summary>
/// Graph に接続できない環境で使う、架空の予定を返すクライアント。
/// 予定は人と日付だけで決まるので、何度読んでも同じ内容になる。
/// 追加・応答・変更・削除はメモリの中だけに反映し、アプリを終了すると元に戻る。
/// タイトルに「エラー」を含めて保存すると、更新の失敗を再現する。
/// </summary>
public sealed class StubCalendarClient(TimeProvider time) : ICalendarClient
{
    private enum Access { Detailed, FreeBusyWithTitle, FreeBusyOnly, Broken, ThrottledOnce }

    private sealed record Person(UserInfo User, Access Access);

    public static readonly UserInfo Me = new("stub-me", "山田 太郎", "yamada@example.com");

    private static readonly Person[] People =
    [
        new(Me, Access.Detailed),
        new(new("stub-sato", "佐藤 美咲", "sato@example.com"), Access.Detailed),
        new(new("stub-suzuki", "鈴木 健太", "suzuki@example.com"), Access.Detailed),
        new(new("stub-takahashi", "高橋 翔", "takahashi@example.com"), Access.FreeBusyWithTitle),
        new(new("stub-tanaka", "田中 直子", "tanaka@example.com"), Access.FreeBusyOnly),
        new(new("stub-ito", "伊藤 大輔", "ito@example.com"), Access.Broken),
        new(new("stub-watanabe", "渡辺 彩", "watanabe@example.com"), Access.ThrottledOnce),
        new(new("stub-nakamura", "中村 蓮", "nakamura@example.com"), Access.Detailed),
        new(new("stub-kobayashi", "小林 優", "kobayashi@example.com"), Access.Detailed),
    ];

    /// <summary>主催者が変えた予定。キーは予定表によらない会議の番号で、値が null ならキャンセル済み。</summary>
    private readonly ConcurrentDictionary<string, Meeting?> _changed = new();

    /// <summary>自分の予定表の予定への応答。false は辞退か削除で、予定表から消える。</summary>
    private readonly ConcurrentDictionary<string, bool> _responses = new();

    private readonly ConcurrentDictionary<string, bool> _throttled = new();

    /// <summary>予定表への書き込みを自分に許している人。この人が主催する予定は、招待されたものも変えられる。</summary>
    private const int Sharing = 1;

    private sealed record Meeting(int Organizer, ScheduleEvent Event);

    /// <summary>応答までの時間。テストでは 0 にする。</summary>
    public TimeSpan Latency { get; init; } = TimeSpan.FromMilliseconds(350);

    /// <summary>初回起動で使う見本のチーム。</summary>
    public static List<Team> CreateSampleTeams() =>
    [
        CreateTeam("開発チーム（見本）", "stub-me", "stub-sato", "stub-suzuki", "stub-takahashi", "stub-tanaka", "stub-nakamura"),
        CreateTeam("取得エラーの確認（見本）", "stub-me", "stub-ito", "stub-watanabe"),
    ];

    private static Team CreateTeam(string name, params string[] userIds) => new()
    {
        Name = name,
        Members = [.. userIds.Select(id => TeamMember.From(People.Single(p => p.User.UserId == id).User))],
    };

    public Task<UserInfo> GetMeAsync(CancellationToken ct) => Task.FromResult(Me);

    public async Task<IReadOnlyList<UserInfo>> SearchUsersAsync(string query, CancellationToken ct)
    {
        await Task.Delay(Latency, time, ct);
        var key = query.Replace(" ", "").Replace("　", "");
        return [.. People.Select(p => p.User).Where(u =>
            u.DisplayName.Replace(" ", "").Contains(key, StringComparison.OrdinalIgnoreCase)
            || u.Mail.Contains(key, StringComparison.OrdinalIgnoreCase))];
    }

    public async Task<IReadOnlyList<ScheduleEvent>> GetDetailsAsync(
        string userId, DateTime startUtc, DateTime endUtc, CancellationToken ct)
    {
        await Task.Delay(Latency, time, ct);
        var person = People.Single(p => p.User.UserId == userId);
        switch (person.Access)
        {
            case Access.FreeBusyWithTitle or Access.FreeBusyOnly:
                throw new CalendarAccessDeniedException("予定表が共有されていません。");
            case Access.Broken:
                throw new HttpRequestException("サーバーに接続できませんでした。");
            case Access.ThrottledOnce when _throttled.TryAdd(userId, true):
                throw new CalendarThrottledException(TimeSpan.FromSeconds(5));
        }
        return Generate(person, startUtc, endUtc);
    }

    public async Task<IReadOnlyList<ScheduleEvent>> GetFreeBusyAsync(
        string mail, DateTime startUtc, DateTime endUtc, CancellationToken ct)
    {
        await Task.Delay(Latency, time, ct);
        var person = People.Single(p => p.User.Mail == mail);
        return [.. Generate(person, startUtc, endUtc).Select(e => e with
        {
            Title = person.Access == Access.FreeBusyWithTitle ? e.Title : null,
            Location = null,
            Body = null,
            Attendees = [],
            Organizer = null,
            IsDetailed = false,
        })];
    }

    public async Task RespondAsync(string eventId, bool accept, string? comment, CancellationToken ct)
    {
        await Task.Delay(Latency, time, ct);
        _responses[eventId] = accept;
    }

    public async Task CancelAsync(string eventId, string? comment, CancellationToken ct)
    {
        await Task.Delay(Latency, time, ct);
        _changed[KeyOf(eventId)] = null;
    }

    public async Task DeleteAsync(string eventId, CancellationToken ct)
    {
        await Task.Delay(Latency, time, ct);
        _responses[eventId] = false;
    }

    public Task<IReadOnlyDictionary<string, EventOrigin>> FindOriginalsAsync(IReadOnlyList<ScheduleEvent> invited, CancellationToken ct)
    {
        var sharing = People[Sharing].User.Mail;
        return Task.FromResult<IReadOnlyDictionary<string, EventOrigin>>(invited.Where(e => e.OrganizerMail == sharing)
            .ToDictionary(e => e.Id, e => new EventOrigin(sharing, $"{Sharing}/{KeyOf(e.Id)}")));
    }

    public async Task CreateAsync(EventDraft draft, string requestId, CancellationToken ct)
    {
        await Task.Delay(Latency, time, ct);
        FailIfAsked(draft.Title);
        var id = $"{DateOnly.FromDateTime(draft.Start).DayNumber}-{requestId}";
        _changed[id] = new Meeting(0, new()
        {
            Id = id,
            Start = draft.Start,
            End = draft.End,
            IsAllDay = draft.IsAllDay,
            Title = draft.Title,
            Body = draft.Body,
            Location = draft.Location,
            Attendees = draft.Attendees,
        });
    }

    private static void FailIfAsked(string? title)
    {
        if (title?.Contains("エラー") == true) throw new HttpRequestException("サーバーに接続できませんでした。");
    }

    public async Task UpdateAsync(ScheduleEvent target, EventChanges changes, CancellationToken ct)
    {
        await Task.Delay(Latency, time, ct);
        FailIfAsked(changes.Title);

        var key = KeyOf(target.Original?.EventId ?? target.Id);
        var meeting = Find(key) ?? throw new HttpRequestException("予定が見つかりません。");
        var e = meeting.Event;
        _changed[key] = meeting with
        {
            Event = e with
            {
                Title = changes.Title ?? e.Title,
                Body = changes.Body ?? e.Body,
                Location = changes.Location ?? e.Location,
                IsAllDay = changes.Period?.IsAllDay ?? e.IsAllDay,
                Start = changes.Period?.Start ?? e.Start,
                End = changes.Period?.End ?? e.End,
                Attendees = changes.Attendees ?? e.Attendees,
            },
        };
    }

    // 予定の ID は「人の番号/会議の番号」。会議の番号の先頭は日付（DayNumber）
    private static string KeyOf(string eventId) => eventId[(eventId.IndexOf('/') + 1)..];

    private Meeting? Find(string key) =>
        _changed.TryGetValue(key, out var changed) ? changed
        : Enumerable.Range(0, People.Length)
            .SelectMany(p => GenerateDay(p, DateOnly.FromDayNumber(int.Parse(key[..key.IndexOf('-')]))))
            .FirstOrDefault(m => m.Event.Id == key);

    private List<ScheduleEvent> Generate(Person person, DateTime startUtc, DateTime endUtc)
    {
        // 複数日の予定を取りこぼさないよう、少し前から作って期間で絞る
        var index = Array.IndexOf(People, person);
        var first = DateOnly.FromDateTime(startUtc).AddDays(-4);
        var last = DateOnly.FromDateTime(endUtc).AddDays(1);
        var meetings = new List<Meeting>();
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            meetings.AddRange(GenerateDay(index, day).Where(m => !_changed.ContainsKey(m.Event.Id)));
        }
        meetings.AddRange(_changed.Values.OfType<Meeting>().Where(m =>
            m.Organizer == index || m.Event.Attendees.Any(a => a.Mail == person.User.Mail)));

        return [.. meetings
            .Select(m => ToCalendarOf(index, m))
            .Where(e => e.Overlaps(startUtc, endUtc) && _responses.GetValueOrDefault(e.Id, true))];
    }

    /// <summary>会議を、その人の予定表に載る形にする。</summary>
    private ScheduleEvent ToCalendarOf(int person, Meeting meeting)
    {
        var id = $"{person}/{meeting.Event.Id}";
        var isOrganizer = meeting.Organizer == person;
        var accepted = isOrganizer || _responses.ContainsKey(id) || meeting.Event.Response == ResponseStatus.Accepted;
        return meeting.Event with
        {
            Id = id,
            Organizer = People[meeting.Organizer].User.DisplayName,
            OrganizerMail = People[meeting.Organizer].User.Mail,
            IsOrganizer = isOrganizer,
            Response = isOrganizer ? ResponseStatus.None : accepted ? ResponseStatus.Accepted : ResponseStatus.NotResponded,
            Status = accepted ? meeting.Event.Status : BusyStatus.Tentative,
        };
    }

    private IEnumerable<Meeting> GenerateDay(int person, DateOnly day)
    {
        var random = new Random(person * 100_003 + day.DayNumber);
        var week = day.DayNumber / 7;
        var number = 0;

        // key を付けた会議は、参加者全員の予定表に同じ番号で載る
        Meeting At(double startHour, double hours, string title, string? location = null, string? body = null,
            int[]? with = null, BusyStatus status = BusyStatus.Busy, bool isPrivate = false, string? key = null,
            int? organizer = null, bool accepted = true, bool online = false, bool recurring = false) => new(organizer ?? person, new()
        {
            Id = $"{day.DayNumber}-{key ?? $"{person}-{number++}"}",
            Start = ToUtc(day, startHour),
            End = ToUtc(day, startHour + hours),
            Title = title,
            Location = location,
            Body = body,
            Attendees = [.. (with ?? []).Where(i => i != (organizer ?? person)).Select(i => new Attendee(People[i].User.DisplayName, People[i].User.Mail))],
            Status = status,
            IsPrivate = isPrivate,
            Response = accepted ? ResponseStatus.Accepted : ResponseStatus.NotResponded,
            IsOnlineMeeting = online,
            IsRecurring = recurring,
        });

        Meeting AllDay(int days, string title, BusyStatus status) => new(person, new()
        {
            Id = $"{day.DayNumber}-{person}-{number++}",
            Start = day.ToDateTime(TimeOnly.MinValue),
            End = day.AddDays(days).ToDateTime(TimeOnly.MinValue),
            IsAllDay = true,
            Title = title,
            Status = status,
        });

        if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            // 隔週の土曜だけ休日の予定を入れ、非稼働日が隠れる週と出る週の両方を確かめられるようにする
            if (person == 1 && day.DayOfWeek == DayOfWeek.Saturday && week % 2 == 0)
            {
                yield return At(10, 3, "サーバー更改の立ち会い", "データセンター", "作業手順書を持参すること。", [1, 2]);
            }
            yield break;
        }

        if (day.DayOfWeek == DayOfWeek.Monday && (person is 0 or 1 or 2 or 3 or 4 or 7))
        {
            yield return At(10, 1, "週次定例", "会議室 A", "先週の進捗と今週の予定の共有。\n各自の課題は前日までに一覧へ記入。", [0, 1, 2, 3, 4, 7], key: "weekly", organizer: 0, recurring: true);
        }
        if (day.DayOfWeek == DayOfWeek.Wednesday && (person is 0 or 1 or 2))
        {
            yield return At(14, 1.5, "設計レビュー", "Teams 会議", "対象: 予定表アプリの基本設計。\n会議に参加: https://example.com/meeting", [0, 1, 2], key: "review", organizer: 1, online: true);
        }
        if (person == 2 && day.DayOfWeek == DayOfWeek.Wednesday)
        {
            yield return At(22, 1, "夜間リリース", "リモート", "切り戻しの判断は 22:40。", [2, 7]);
        }
        if (person == 0 && day.DayOfWeek == DayOfWeek.Tuesday)
        {
            // 時間が重なる予定
            yield return At(13, 2, "顧客打ち合わせ", "本社 5F", "見積もりの前提を確認する。", [0, 7], online: true);
            yield return At(14, 1, "採用面接", "会議室 C", null, [0, 8], organizer: 8, accepted: false);
        }
        if (person == 1 && day.DayOfWeek == DayOfWeek.Thursday)
        {
            yield return At(16, 1, "通院", "駅前クリニック", isPrivate: true);
        }
        if (person == 7 && day.DayOfWeek == DayOfWeek.Thursday && week % 2 == 0)
        {
            yield return AllDay(2, "大阪出張", BusyStatus.OutOfOffice);
        }
        if (person == 4 && day.DayOfWeek == DayOfWeek.Friday)
        {
            yield return AllDay(1, "有給休暇", BusyStatus.OutOfOffice);
        }

        string[] titles = ["1on1", "見積もりの確認", "仕様相談", "資料作成", "コードレビュー", "問い合わせ対応", "勉強会", "ベンダー打ち合わせ"];
        BusyStatus[] statuses = [BusyStatus.Busy, BusyStatus.Busy, BusyStatus.Busy, BusyStatus.Tentative, BusyStatus.Free, BusyStatus.WorkingElsewhere];
        foreach (var slot in new[] { 9.5, 11, 13, 15.5, 17 })
        {
            if (random.NextDouble() > 0.45) continue;
            var other = random.Next(People.Length);
            yield return At(slot, random.Next(1, 4) * 0.5, titles[random.Next(titles.Length)],
                with: [person, other], organizer: random.Next(3) == 0 ? other : person, status: statuses[random.Next(statuses.Length)]);
        }
    }

    private DateTime ToUtc(DateOnly day, double hour) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue).AddHours(hour), time.LocalTimeZone);
}
