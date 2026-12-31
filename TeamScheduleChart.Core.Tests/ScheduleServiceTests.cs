namespace TeamScheduleChart.Core.Tests;

public class ScheduleServiceTests
{
    private static readonly DateOnly Mon = new(2026, 12, 14);
    private static readonly TeamMember Me = new() { UserId = "me", Mail = "me@example.com" };
    private static readonly TeamMember Other = new() { UserId = "other", Mail = "other@example.com" };

    private readonly FakeTime _time = new(new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero));
    private readonly FakeClient _client = new();
    private readonly ScheduleService _service;

    public ScheduleServiceTests() => _service = new ScheduleService(_client, "me", _time);

    private Task<MemberSchedule> Get(TeamMember m, int from, int to, bool force = false) =>
        _service.GetAsync(m, Mon.AddDays(from), Mon.AddDays(to), force, default);

    private static ScheduleEvent Event(string id, DateTime startUtc, double hours = 1) =>
        new() { Id = id, Start = startUtc, End = startUtc.AddHours(hours), Title = id, Attendees = [new("a", "a@example.com")], Body = "b" };

    [Fact]
    public async Task 二回目はキャッシュから返し_足りない日だけを取りに行く()
    {
        await Get(Me, 0, 5);
        await Get(Me, 1, 2);
        Assert.Single(_client.Requests);

        await Get(Me, 3, 7);
        Assert.Equal(2, _client.Requests.Count);
        // 12/19 0:00 JST から
        Assert.Equal(new DateTime(2026, 12, 18, 15, 0, 0), _client.Requests[1].Start);
        Assert.Equal(new DateTime(2026, 12, 20, 15, 0, 0), _client.Requests[1].End);
    }

    [Fact]
    public async Task 有効期間を過ぎたら取得し直す()
    {
        await Get(Me, 0, 1);
        _time.Advance(ScheduleService.CacheLifetime - TimeSpan.FromSeconds(1));
        await Get(Me, 0, 1);
        Assert.Single(_client.Requests);
        _time.Advance(TimeSpan.FromSeconds(1));
        await Get(Me, 0, 1);
        Assert.Equal(2, _client.Requests.Count);
    }

    [Fact]
    public async Task 強制リロードは有効期間内でも取得し_範囲外は残す()
    {
        await Get(Me, 0, 5);
        await Get(Me, 1, 2, force: true);
        Assert.Equal(2, _client.Requests.Count);
        await Get(Me, 0, 5);
        Assert.Equal(2, _client.Requests.Count);
    }

    [Fact]
    public async Task 失敗したら前の予定を残してエラーを返す()
    {
        _client.Events = [Event("e", new(2026, 12, 14, 1, 0, 0))];
        await Get(Me, 0, 1);
        _client.Failure = () => new HttpRequestException("接続できません");
        var result = await Get(Me, 0, 1, force: true);
        Assert.Equal("接続できません", result.Error);
        Assert.Single(result.Events);
        Assert.NotNull(result.FetchedAt);
    }

    [Fact]
    public async Task 詳細を読めない相手は空き時間取得に切り替える()
    {
        _client.Events = [Event("e", new(2026, 12, 14, 1, 0, 0))];
        _client.DenyDetails = true;
        var result = await Get(Other, 0, 1);
        Assert.Null(result.Error);
        Assert.True(result.IsLimited);
        var e = Assert.Single(result.Events);
        Assert.False(e.IsDetailed);
        Assert.Empty(e.Attendees);
        Assert.Null(e.Body);
    }

    [Fact]
    public async Task 自分の予定は空き時間取得に切り替えない()
    {
        _client.DenyDetails = true;
        Assert.NotNull((await Get(Me, 0, 1)).Error);
        Assert.Single(_client.Requests);
    }

    [Fact]
    public async Task 他人の非公開の予定は中身を落とす()
    {
        _client.Events = [Event("secret", new(2026, 12, 14, 1, 0, 0)) with { IsPrivate = true, Location = "x" }];
        var other = Assert.Single((await Get(Other, 0, 1)).Events);
        Assert.Equal("非公開の予定", other.DisplayTitle);
        Assert.Null(other.Location);
        Assert.Null(other.Body);
        Assert.Empty(other.Attendees);
        Assert.Equal("secret", Assert.Single((await Get(Me, 0, 1)).Events).DisplayTitle);
    }

    [Fact]
    public async Task 時刻はPCの時刻に直し_終日の予定は直さない()
    {
        _client.Events =
        [
            Event("timed", new(2026, 12, 14, 1, 0, 0)),
            new() { Id = "allday", IsAllDay = true, Start = new(2026, 12, 14), End = new(2026, 12, 15) },
        ];
        var events = (await Get(Me, 0, 2)).Events;
        Assert.Equal(new DateTime(2026, 12, 14, 10, 0, 0), events.Single(e => e.Id == "timed").Start);
        Assert.Equal(new DateTime(2026, 12, 14), events.Single(e => e.Id == "allday").Start);
        Assert.DoesNotContain((await Get(Me, 1, 2)).Events, e => e.Id == "allday");
    }

    [Fact]
    public async Task 複数日の予定は一つにまとめ_どの日から見ても出る()
    {
        _client.Events = [Event("trip", new(2026, 12, 14, 1, 0, 0), hours: 50)];
        Assert.Single((await Get(Me, 0, 5)).Events);
        Assert.Single((await Get(Me, 2, 3)).Events);
        Assert.Empty((await Get(Me, 3, 4)).Events);
    }

    [Fact]
    public async Task 制限を受けたら指定の時間だけ待って再試行する()
    {
        var count = 0;
        _client.Failure = () => count++ == 0 ? new CalendarThrottledException(TimeSpan.FromSeconds(30)) : null;
        DateTimeOffset? until = null;
        _service.Throttled += t => until = t;
        var expected = _time.GetUtcNow().AddSeconds(30);

        var result = await Get(Me, 0, 1);

        Assert.Null(result.Error);
        Assert.Equal(expected, until);
        Assert.Contains(TimeSpan.FromSeconds(30), _time.Delays);
        Assert.Equal(2, _client.Requests.Count);
    }

    [Fact]
    public async Task 取り消しはエラー扱いにしない()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _service.GetAsync(Me, Mon, Mon.AddDays(1), false, cts.Token));
    }

    [Fact]
    public async Task 期限切れの予定も先に表示できる()
    {
        Assert.Null(_service.Peek(Me, Mon, Mon.AddDays(1)));
        await Get(Me, 0, 1);
        _time.Advance(TimeSpan.FromHours(1));
        Assert.NotNull(_service.Peek(Me, Mon, Mon.AddDays(1)));
    }

    [Theory]
    [InlineData(true, true, 1, EventKind.Organized)]
    [InlineData(true, true, 0, EventKind.Personal)]
    [InlineData(true, false, 1, EventKind.Invited)]
    [InlineData(false, true, 1, EventKind.Others)]
    public async Task 予定の種類で許す操作を決める(bool mine, bool organizer, int attendees, EventKind kind)
    {
        _client.Events = [Event("e", new(2026, 12, 14, 1, 0, 0)) with
        {
            IsOrganizer = organizer,
            Attendees = [.. Enumerable.Range(0, attendees).Select(i => new Attendee($"{i}", $"{i}@example.com"))],
        }];
        var e = Assert.Single((await Get(mine ? Me : Other, 0, 1)).Events);
        Assert.Equal(kind, e.Kind);
        Assert.Equal(kind == EventKind.Invited, e.CanRespond);
        Assert.Equal(kind is EventKind.Personal or EventKind.Organized, e.CanEdit);
        Assert.Equal(kind != EventKind.Others, e.CanDelete);

        if (!e.CanRespond) await Assert.ThrowsAsync<InvalidOperationException>(() => _service.RespondAsync(e, true, null, default));
        if (!e.CanEdit) await Assert.ThrowsAsync<InvalidOperationException>(() => _service.UpdateAsync(e, new() { Title = "x" }, default));
        if (!e.CanDelete) await Assert.ThrowsAsync<InvalidOperationException>(() => _service.DeleteAsync(e, null, default));
        Assert.Empty(_client.Writes);
    }

    private async Task<ScheduleEvent> MyEvent(int attendees = 0)
    {
        _client.Events = [Event("e", new(2026, 12, 14, 1, 0, 0)) with
        {
            IsOrganizer = true, Attendees = attendees == 0 ? [] : [new("a", "a@example.com")],
        }];
        return Assert.Single((await Get(Me, 0, 5)).Events);
    }

    [Fact]
    public async Task 変更は時刻をUTCに直して送り_前後の日だけを全員分読み直す()
    {
        var e = await MyEvent();
        await Get(Other, 0, 5);
        var changes = new EventChanges { Period = new(false, new(2026, 12, 16, 9, 0, 0), new(2026, 12, 16, 10, 0, 0)) };

        await _service.UpdateAsync(e, changes, default);

        Assert.Equal(new EventPeriod(false, new(2026, 12, 16, 0, 0, 0), new(2026, 12, 16, 1, 0, 0)), _client.Updated!.Period);
        _client.Requests.Clear();
        await Get(Me, 1, 2);
        await Get(Me, 3, 5);
        Assert.Empty(_client.Requests);
        await Get(Me, 0, 1);
        await Get(Me, 2, 3);
        await Get(Other, 0, 1);
        Assert.Equal(3, _client.Requests.Count);
    }

    [Fact]
    public async Task 変更が無ければ送らない()
    {
        await _service.UpdateAsync(await MyEvent(), new EventChanges(), default);
        Assert.Empty(_client.Writes);
    }

    [Fact]
    public async Task 会議はキャンセルし_自分だけの予定は削除する()
    {
        await _service.DeleteAsync(await MyEvent(attendees: 1), "中止", default);
        _time.Advance(TimeSpan.FromHours(1));
        await _service.DeleteAsync(await MyEvent(), null, default);
        Assert.Equal(["cancel e 中止", "delete e"], _client.Writes);
    }

    [Fact]
    public async Task 変更に失敗したら例外で知らせ_キャッシュは捨てる()
    {
        var e = await MyEvent();
        _client.Failure = () => new HttpRequestException("接続できません");
        await Assert.ThrowsAsync<HttpRequestException>(() => _service.DeleteAsync(e, null, default));
        Assert.Single(_client.Writes);
        Assert.Empty(_service.Peek(Me, Mon, Mon.AddDays(5))!.Events);
    }

    [Fact]
    public async Task 変更の前に始めた取得の結果はキャッシュに残さない()
    {
        var e = await MyEvent();
        var pause = new TaskCompletionSource();
        _client.Pause = pause.Task;
        var reading = Get(Me, 0, 1, force: true);
        _client.Pause = null;
        await _service.DeleteAsync(e, null, default);
        _client.Events = [];
        pause.SetResult();
        Assert.Empty((await reading).Events);
    }

    [Fact]
    public async Task 主催者の予定表を変えられる招待だけ編集を許す()
    {
        var start = new DateTime(2026, 12, 14, 1, 0, 0);
        _client.Events = [Event("a", start) with { IsOrganizer = false }, Event("b", start) with { IsOrganizer = false }, Event("mine", start) with { IsOrganizer = true }];
        _client.Originals = invited =>
        {
            Assert.Equal(["a", "b"], invited.Select(e => e.Id).Order());
            return new() { ["a"] = new("boss@example.com", "original") };
        };
        var events = (await Get(Me, 0, 1)).Events.ToDictionary(e => e.Id);

        Assert.Equal((true, true), (events["a"].CanEdit, events["a"].CanRespond));
        Assert.False(events["b"].CanEdit);
        await _service.UpdateAsync(events["a"], new() { Title = "x" }, default);
        Assert.Equal(["update original"], _client.Writes);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.UpdateAsync(events["b"], new() { Title = "x" }, default));

        // 権限を調べられなくても、予定は見せる
        _client.Originals = _ => throw new HttpRequestException("失敗");
        var shown = await Get(Me, 0, 1, force: true);
        Assert.Equal((3, null), (shown.Events.Count, shown.Error));
        Assert.All(shown.Events.Where(e => e.Id != "mine"), e => Assert.False(e.CanEdit));
    }

    [Fact]
    public async Task 追加は時刻をUTCに直して送り_その日を全員分読み直す()
    {
        await Get(Me, 0, 5);
        await Get(Other, 0, 5);
        _client.Requests.Clear();
        await _service.CreateAsync(new("新", "", false, new(2026, 12, 15, 9, 0, 0), new(2026, 12, 15, 10, 0, 0), []), "r1", default);

        Assert.Equal(["create r1"], _client.Writes);
        Assert.Equal((new DateTime(2026, 12, 15, 0, 0, 0), new DateTime(2026, 12, 15, 1, 0, 0)), (_client.Created!.Start, _client.Created.End));
        await Get(Me, 0, 1);
        await Get(Me, 2, 5);
        Assert.Empty(_client.Requests);
        await Get(Me, 1, 2);
        await Get(Other, 1, 2);
        Assert.Equal(2, _client.Requests.Count);

        await _service.CreateAsync(new("終日", "", true, new(2026, 12, 15), new(2026, 12, 16), []), "r2", default);
        Assert.Equal(new DateTime(2026, 12, 15), _client.Created.Start);
        var readOnly = new ScheduleService(_client, "me", _time, isReadOnly: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => readOnly.CreateAsync(_client.Created, "r3", default));
        Assert.Equal(2, _client.Writes.Count);
    }

    [Fact]
    public void 変えた項目だけを取り出す()
    {
        var e = Event("e", new(2026, 12, 14, 10, 0, 0)) with { Body = "1\n2" };
        var same = new EventDraft("e", "1\r\n2", false, e.Start, e.End, [new("別名", "A@example.com")]);
        Assert.True(EventChanges.Between(e, same).IsEmpty);

        var changes = EventChanges.Between(e, same with { Title = "新", Attendees = [] });
        Assert.Equal("新", changes.Title);
        Assert.Empty(changes.Attendees!);
        Assert.Null(changes.Body);
        Assert.Null(changes.Period);
        Assert.Null(changes.Location);
        Assert.True(EventChanges.Between(e, same with { Location = "" }).IsEmpty);
        Assert.Equal("会議室", EventChanges.Between(e, same with { Location = "会議室" }).Location);

        Assert.Equal("", EventChanges.Between(e, same with { Body = "" }).Body);
        Assert.Null(EventChanges.Between(e with { IsOnlineMeeting = true }, same with { Body = "" }).Body);
    }

    private sealed class FakeClient : ICalendarClient
    {
        public List<(DateTime Start, DateTime End)> Requests { get; } = [];
        public List<ScheduleEvent> Events { get; set; } = [];
        public Func<Exception?>? Failure { get; set; }
        public bool DenyDetails { get; set; }
        public Task? Pause { get; set; }
        public List<string> Writes { get; } = [];
        public EventChanges? Updated { get; private set; }

        private Task Write(string text)
        {
            Writes.Add(text);
            return Failure?.Invoke() is { } ex ? Task.FromException(ex) : Task.CompletedTask;
        }

        public Task RespondAsync(string eventId, bool accept, string? comment, CancellationToken ct) => Write($"respond {eventId} {accept}");
        public Task CancelAsync(string eventId, string? comment, CancellationToken ct) => Write($"cancel {eventId} {comment}");
        public Task DeleteAsync(string eventId, CancellationToken ct) => Write($"delete {eventId}");
        public Task UpdateAsync(ScheduleEvent e, EventChanges changes, CancellationToken ct)
        {
            Updated = changes;
            return Write($"update {e.Original?.EventId ?? e.Id}");
        }

        public EventDraft? Created { get; private set; }
        public Func<IReadOnlyList<ScheduleEvent>, Dictionary<string, EventOrigin>> Originals { get; set; } = _ => [];

        public Task CreateAsync(EventDraft draft, string requestId, CancellationToken ct)
        {
            Created = draft;
            return Write($"create {requestId}");
        }

        public Task<IReadOnlyDictionary<string, EventOrigin>> FindOriginalsAsync(IReadOnlyList<ScheduleEvent> invited, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, EventOrigin>>(Originals(invited));

        public Task<UserInfo> GetMeAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<UserInfo>> SearchUsersAsync(string query, CancellationToken ct) => throw new NotSupportedException();

        public async Task<IReadOnlyList<ScheduleEvent>> GetDetailsAsync(string userId, DateTime startUtc, DateTime endUtc, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Requests.Add((startUtc, endUtc));
            if (DenyDetails) throw new CalendarAccessDeniedException("権限なし");
            if (Failure?.Invoke() is { } ex) throw ex;
            var events = Events;
            if (Pause is not null) await Pause;
            return events;
        }

        public Task<IReadOnlyList<ScheduleEvent>> GetFreeBusyAsync(string mail, DateTime startUtc, DateTime endUtc, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ScheduleEvent>>(Events);
    }
}
