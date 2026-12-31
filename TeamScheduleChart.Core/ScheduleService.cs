using System.Collections.Concurrent;

namespace TeamScheduleChart.Core;

/// <summary>メンバー 1 人分の取得結果。</summary>
/// <param name="FetchedAt">表示している予定の取得時刻。1 日分も持っていなければ null。</param>
/// <param name="Error">取得に失敗したときの説明。このとき Events は前に取得できていた分。</param>
/// <param name="IsLimited">空き時間取得の結果を含むか。</param>
public sealed record MemberSchedule(
    IReadOnlyList<ScheduleEvent> Events, DateTimeOffset? FetchedAt, string? Error, bool IsLimited)
{
    /// <summary>失敗の原因が、サインインの期限切れか。</summary>
    public bool NeedsSignIn { get; init; }
}

/// <summary>
/// 予定の取得とキャッシュ。キャッシュはメンバーと日の組ごとに、メモリにだけ持つ。
/// </summary>
public sealed class ScheduleService(ICalendarClient client, string myUserId, TimeProvider time, bool isReadOnly = false)
{
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(10);

    private const int MaxRetries = 3;

    /// <summary>Graph が 1 つのメールボックスに許す同時要求の数。</summary>
    private const int MaxConcurrentPerMailbox = 4;

    private sealed record CachedDay(IReadOnlyList<ScheduleEvent> Events, DateTimeOffset FetchedAt, bool IsLimited);

    private readonly ConcurrentDictionary<(string UserId, DateOnly Day), CachedDay> _cache = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new();
    public string MyUserId { get; } = myUserId;

    private long _blockedUntilTicks;

    /// <summary>予定を変えるたびに増やす。変更の前に始めた取得の結果を、古いものとして見分けるために使う。</summary>
    private int _version;

    /// <summary>制限による待機が始まったときに、再開予定の時刻を知らせる。</summary>
    public event Action<DateTimeOffset>? Throttled;

    /// <summary>期限切れも含め、いま持っている分を返す。1 日分も無ければ null。</summary>
    public MemberSchedule? Peek(TeamMember member, DateOnly from, DateOnly to)
    {
        var result = Collect(member, from, to, error: null);
        return result.FetchedAt is null ? null : result;
    }

    /// <summary>期間 [from, to) の予定を返す。取得の失敗は例外にせず、結果の Error に入れる。</summary>
    /// <param name="force">有効期間内のキャッシュも取得し直す。</param>
    public async Task<MemberSchedule> GetAsync(
        TeamMember member, DateOnly from, DateOnly to, bool force, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var missing = Days(from, to)
            .Where(d => force
                || !_cache.TryGetValue((member.UserId, d), out var c)
                || now - c.FetchedAt >= CacheLifetime)
            .ToList();
        if (missing.Count == 0) return Collect(member, from, to, error: null);

        try
        {
            // 足りない日が飛び飛びでも、要求は 1 回にまとめる
            await FetchAsync(member, missing[0], missing[^1].AddDays(1), ct);
            return Collect(member, from, to, error: null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Collect(member, from, to, ex.Message) with { NeedsSignIn = ex is CalendarSignInRequiredException };
        }
    }

    /// <summary>招待に応答する。失敗は例外で知らせる（以下の操作も同じ）。</summary>
    public Task RespondAsync(ScheduleEvent e, bool accept, string? comment, CancellationToken ct)
    {
        Require(e.CanRespond);
        return ChangeAsync([PeriodOf(e)], () => client.RespondAsync(e.Id, accept, comment, ct), ct);
    }

    public Task UpdateAsync(ScheduleEvent e, EventChanges changes, CancellationToken ct)
    {
        Require(e.CanEdit);
        if (changes.IsEmpty) return Task.CompletedTask;
        var sent = changes.Period is { IsAllDay: false } p
            ? changes with { Period = p with { Start = ToUtc(p.Start), End = ToUtc(p.End) } }
            : changes;
        return ChangeAsync([PeriodOf(e), changes.Period ?? PeriodOf(e)], () => client.UpdateAsync(e, sent, ct), ct);
    }

    /// <param name="requestId">失敗した後に同じ内容を送り直すときは、同じ番号を渡す。</param>
    public Task CreateAsync(EventDraft draft, string requestId, CancellationToken ct)
    {
        Require(!isReadOnly);
        var sent = draft.IsAllDay ? draft : draft with { Start = ToUtc(draft.Start), End = ToUtc(draft.End) };
        return ChangeAsync([new(draft.IsAllDay, draft.Start, draft.End)], () => client.CreateAsync(sent, requestId, ct), ct);
    }

    /// <summary>予定を削除する。自分が主催する会議はキャンセルになり、comment を参加者へ送る。</summary>
    public Task DeleteAsync(ScheduleEvent e, string? comment, CancellationToken ct)
    {
        Require(e.CanDelete);
        return ChangeAsync([PeriodOf(e)], () => e.Kind == EventKind.Organized
            ? client.CancelAsync(e.Id, comment, ct)
            : client.DeleteAsync(e.Id, ct), ct);
    }

    private static void Require(bool allowed)
    {
        if (!allowed) throw new InvalidOperationException("この予定にはその操作を行えません。");
    }

    private static EventPeriod PeriodOf(ScheduleEvent e) => new(e.IsAllDay, e.Start, e.End);

    /// <param name="affected">変更の前後で予定がある時間帯。</param>
    private async Task ChangeAsync(IReadOnlyList<EventPeriod> affected, Func<Task> request, CancellationToken ct)
    {
        try
        {
            await SendAsync(MyUserId, async () => { await request(); return true; }, ct);
        }
        finally
        {
            // 失敗しても反映されていることがあるので、成否によらず読み直させる。
            // 会議はほかのメンバーの予定表にも載っているため、その日の全員分を捨てる
            Interlocked.Increment(ref _version);
            foreach (var period in affected) Forget(period.Start, period.End);
        }
    }

    private void Forget(DateTime start, DateTime end)
    {
        var from = DateOnly.FromDateTime(start);
        var to = DateOnly.FromDateTime(end);
        foreach (var key in _cache.Keys.Where(k => k.Day >= from && k.Day <= to)) _cache.TryRemove(key, out _);
    }

    private async Task FetchAsync(TeamMember member, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var startUtc = ToUtc(from);
        var endUtc = ToUtc(to);
        var isMe = member.UserId == MyUserId;
        var limited = false;
        IReadOnlyList<ScheduleEvent> raw;
        var version = Volatile.Read(ref _version);

        try
        {
            raw = await SendAsync(member.UserId,
                () => client.GetDetailsAsync(member.UserId, startUtc, endUtc, ct), ct);
        }
        catch (CalendarAccessDeniedException) when (!isMe)
        {
            // 空き時間取得は、自分のメールボックスへの要求として数えられる
            raw = await SendAsync(MyUserId,
                () => client.GetFreeBusyAsync(member.Mail, startUtc, endUtc, ct), ct);
            limited = true;
        }

        if (isMe && !isReadOnly) raw = await AddOriginalsAsync(raw, ct);

        if (version != Volatile.Read(ref _version))
        {
            await FetchAsync(member, from, to, ct);
            return;
        }

        var events = raw.Select(e => Normalize(e, isMe, limited)).ToList();
        var fetchedAt = time.GetUtcNow();
        foreach (var day in Days(from, to))
        {
            var start = day.ToDateTime(TimeOnly.MinValue);
            var ofDay = events.Where(e => e.Overlaps(start, start.AddDays(1))).ToList();
            _cache[(member.UserId, day)] = new CachedDay(ofDay, fetchedAt, limited);
        }
    }

    /// <summary>招待された予定に、変える権限のある元の予定を付ける。</summary>
    private async Task<IReadOnlyList<ScheduleEvent>> AddOriginalsAsync(IReadOnlyList<ScheduleEvent> events, CancellationToken ct)
    {
        var invited = events.Where(e => !e.IsOrganizer).ToList();
        if (invited.Count == 0) return events;
        try
        {
            var originals = await SendAsync(MyUserId, () => client.FindOriginalsAsync(invited, ct), ct);
            return [.. events.Select(e => originals.TryGetValue(e.Id, out var original) ? e with { Original = original } : e)];
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // 編集できるかどうかが分からないだけなので、予定は見せる
            return events;
        }
    }

    private async Task<T> SendAsync<T>(string mailbox, Func<Task<T>> request, CancellationToken ct)
    {
        var gate = _gates.GetOrAdd(mailbox, _ => new SemaphoreSlim(MaxConcurrentPerMailbox));
        for (var attempt = 0; ; attempt++)
        {
            await WaitWhileBlockedAsync(ct);
            await gate.WaitAsync(ct);
            try
            {
                return await request();
            }
            catch (CalendarThrottledException ex) when (attempt < MaxRetries)
            {
                Block(ex.RetryAfter);
            }
            finally
            {
                gate.Release();
            }
        }
    }

    private void Block(TimeSpan retryAfter)
    {
        var until = time.GetUtcNow() + retryAfter;
        long current;
        do
        {
            current = Interlocked.Read(ref _blockedUntilTicks);
            if (until.UtcTicks <= current) return;
        }
        while (Interlocked.CompareExchange(ref _blockedUntilTicks, until.UtcTicks, current) != current);
        Throttled?.Invoke(until);
    }

    /// <summary>待機中は、強制リロードを含むすべての要求を止める。</summary>
    private async Task WaitWhileBlockedAsync(CancellationToken ct)
    {
        while (true)
        {
            var wait = Interlocked.Read(ref _blockedUntilTicks) - time.GetUtcNow().UtcTicks;
            if (wait <= 0) return;
            // タイマーの丸めで早く目覚めないよう、ミリ秒に切り上げる
            var ms = Math.Ceiling(TimeSpan.FromTicks(wait).TotalMilliseconds);
            await Task.Delay(TimeSpan.FromMilliseconds(ms), time, ct);
        }
    }

    private ScheduleEvent Normalize(ScheduleEvent e, bool isMe, bool limited)
    {
        if (!e.IsAllDay)
        {
            e = e with { Start = ToLocal(e.Start), End = ToLocal(e.End) };
        }
        e = e with { IsMine = isMe, IsReadOnly = isReadOnly };
        if (limited)
        {
            e = e with
            {
                IsDetailed = false, Attendees = [], Organizer = null, OrganizerMail = null, Body = null,
                // 空き時間には終日かどうかの区別が無いので、0:00 から 0:00 までなら終日とみなす
                IsAllDay = e.IsAllDay || (e.End > e.Start && e.Start.TimeOfDay == TimeSpan.Zero && e.End.TimeOfDay == TimeSpan.Zero),
            };
        }
        // 非公開の予定は、画面に出さないだけでなくキャッシュにも中身を残さない
        if (e.IsPrivate && !isMe)
        {
            e = e with { Title = null, Location = null, Body = null, Attendees = [], Organizer = null, OrganizerMail = null };
        }
        return e;
    }

    private MemberSchedule Collect(TeamMember member, DateOnly from, DateOnly to, string? error)
    {
        var days = Days(from, to)
            .Select(d => _cache.GetValueOrDefault((member.UserId, d)))
            .OfType<CachedDay>()
            .ToList();
        var events = days.SelectMany(d => d.Events)
            .DistinctBy(e => e.Id)
            .OrderBy(e => e.Start).ThenByDescending(e => e.End)
            .ToList();
        return new MemberSchedule(
            events,
            days.Count == 0 ? null : days.Min(d => d.FetchedAt),
            error,
            days.Any(d => d.IsLimited));
    }

    private DateTime ToLocal(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), time.LocalTimeZone);

    private DateTime ToUtc(DateOnly day) => ToUtc(day.ToDateTime(TimeOnly.MinValue));

    private DateTime ToUtc(DateTime local)
    {
        // 夏時間の切り替えで存在しない時刻は、存在する最初の時刻にする
        while (time.LocalTimeZone.IsInvalidTime(local)) local = local.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(local, time.LocalTimeZone);
    }

    private static IEnumerable<DateOnly> Days(DateOnly from, DateOnly to)
    {
        for (var d = from; d < to; d = d.AddDays(1)) yield return d;
    }
}
