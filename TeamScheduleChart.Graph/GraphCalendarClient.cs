using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using TeamScheduleChart.Core;

namespace TeamScheduleChart.Graph;

/// <summary>Microsoft Graph の予定表。</summary>
/// <param name="getToken">要求ごとに呼び、有効なアクセストークンを受け取る。</param>
/// <param name="zone">終日の予定の日付を決めるタイムゾーン。</param>
/// <param name="canSearch">組織のユーザーを検索する権限があるか。</param>
/// <param name="canEditShared">ほかの人の予定表でも、相手が許していれば変えてよいか。</param>
/// <param name="isPersonal">
/// 個人の Microsoft アカウントか。他人を探すことも空き時間取得もできないので、自分の一覧にある予定表を並べる。
/// 本人以外の利用者の ID には、予定表の ID を使う。
/// </param>
public sealed class GraphCalendarClient(
    HttpClient http, Func<CancellationToken, Task<string>> getToken, TimeZoneInfo zone,
    bool canSearch = true, bool canEditShared = false, bool isPersonal = false) : ICalendarClient
{
    private const string Root = "https://graph.microsoft.com/v1.0/";
    private const string UserFields = "id,displayName,mail,userPrincipalName";
    private const string EventFields =
        "id,subject,body,start,end,isAllDay,location,attendees,organizer,isOrganizer,responseStatus,isOnlineMeeting,type,sensitivity,showAs,iCalUId";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromSeconds(10);

    /// <summary>主催者のメールアドレスごとの、その人の予定表を変えられるか。</summary>
    private readonly ConcurrentDictionary<string, bool> _editable = new(StringComparer.OrdinalIgnoreCase);

    private string? _myId;

    public async Task<UserInfo> GetMeAsync(CancellationToken ct) => ToUserInfo(await GetProfileAsync(ct));

    internal async Task<GraphUser> GetProfileAsync(CancellationToken ct)
    {
        var user = await SendAsync<GraphUser>(HttpMethod.Get, $"me?$select={UserFields}", null, ct);
        _myId = user.Id;
        return user;
    }

    public UserLookup UserLookup => canSearch ? UserLookup.NameOrMail : UserLookup.Mail;
    public UserLookup CalendarLookup => isPersonal ? UserLookup.CalendarName : UserLookup;

    public async Task<IReadOnlyList<UserInfo>> SearchCalendarsAsync(string query, CancellationToken ct)
    {
        if (!isPersonal) return await SearchUsersAsync(query, ct);
        var me = await GetMeAsync(ct);
        var calendars = await GetAllAsync<GraphCalendarItem>("me/calendars?$select=id,name,isDefaultCalendar&$top=100", ct);
        return [.. calendars
            // 既定の予定表は自分の行になるので、自分の名前でも見つかるようにする
            .Where(c => Contains(c.Name) || (c.IsDefaultCalendar == true && (Contains(me.DisplayName) || Contains(me.Mail))))
            .Select(c => c.IsDefaultCalendar == true ? me : new UserInfo(c.Id, NullIfEmpty(c.Name) ?? "（名前なし）", ""))];

        bool Contains(string? text) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
    }

    public async Task<IReadOnlyList<UserInfo>> SearchUsersAsync(string query, CancellationToken ct)
    {
        if (!canSearch) return await FindByMailAsync(query, ct);
        var text = query.Replace("\\", "\\\\").Replace("\"", "\\\"");
        var search = Uri.EscapeDataString(string.Join(" OR ",
            new[] { "displayName", "mail", "userPrincipalName" }.Select(f => $"\"{f}:{text}\"")));
        // $search はこのヘッダーが無いと受け付けられない
        var page = await SendAsync<GraphPage<GraphUser>>(HttpMethod.Get,
            $"users?$search={search}&$select={UserFields}&$top=25", null, ct, ("ConsistencyLevel", "eventual"));
        return [.. page.Value.Select(ToUserInfo)];
    }

    /// <summary>入力されたメールアドレスの人がいるものとして返す。予定の取得は、ID の代わりにアドレスでもできる。</summary>
    private async Task<IReadOnlyList<UserInfo>> FindByMailAsync(string mail, CancellationToken ct)
    {
        if (mail.Split('@') is not [{ Length: > 0 } name, { Length: > 0 }] || mail.Any(char.IsWhiteSpace)) return [];
        // 自分は ID で見分けるので、アドレスで足しても ID を持たせる
        var me = await GetProfileAsync(ct);
        return OwnsMail(me, mail) ? [ToUserInfo(me)] : [new UserInfo(mail.ToLowerInvariant(), name, mail)];
    }

    internal static bool OwnsMail(GraphUser user, string mail) =>
        mail.Equals(user.Mail, StringComparison.OrdinalIgnoreCase)
        || mail.Equals(user.UserPrincipalName, StringComparison.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<ScheduleEvent>> GetDetailsAsync(
        string userId, DateTime startUtc, DateTime endUtc, CancellationToken ct)
    {
        try
        {
            return [.. (await GetViewAsync<GraphEvent>(userId, startUtc, endUtc, EventFields, ct)).Select(ToEvent)];
        }
        // 共有されていない予定表は、403 のほか 404（見つからない）で返ることもある
        catch (GraphException ex) when (!isPersonal && ex.Status is (HttpStatusCode.Forbidden or HttpStatusCode.NotFound))
        {
            throw new CalendarAccessDeniedException(ex.Message);
        }
    }

    private Task<List<T>> GetViewAsync<T>(string user, DateTime startUtc, DateTime endUtc, string fields, CancellationToken ct)
    {
        var calendar = !isPersonal ? $"users/{Uri.EscapeDataString(user)}/calendar"
            : user == _myId ? "me/calendar"
            : $"me/calendars/{Uri.EscapeDataString(user)}";
        return GetAllAsync<T>($"{calendar}/calendarView?startDateTime={Format(startUtc)}Z&endDateTime={Format(endUtc)}Z&$select={fields}&$top=250", ct);
    }

    /// <summary>続きのページも読む。</summary>
    private async Task<List<T>> GetAllAsync<T>(string? url, CancellationToken ct)
    {
        var items = new List<T>();
        while (url is not null)
        {
            var page = await SendAsync<GraphPage<T>>(HttpMethod.Get, url, null, ct,
                ("Prefer", "outlook.timezone=\"UTC\", outlook.body-content-type=\"text\""));
            items.AddRange(page.Value);
            url = page.NextLink;
        }
        return items;
    }

    /// <summary>予定の ID は予定表ごとに違うので、主催者の予定表から同じ予定を探す。</summary>
    public async Task<IReadOnlyDictionary<string, EventOrigin>> FindOriginalsAsync(IReadOnlyList<ScheduleEvent> invited, CancellationToken ct)
    {
        var found = new ConcurrentDictionary<string, EventOrigin>();
        if (!canEditShared) return found;
        var organizers = invited.Where(e => e.OrganizerMail is not null && e.SharedId is not null)
            .GroupBy(e => e.OrganizerMail!, StringComparer.OrdinalIgnoreCase);
        await Parallel.ForEachAsync(organizers, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (events, token) =>
        {
            if (!await CanEditCalendarAsync(events.Key, token)) return;
            // 終日の予定の時刻は UTC ではないので、時差のぶん広げて探す
            var originals = (await GetViewAsync<GraphEventId>(events.Key,
                    events.Min(e => e.Start).AddDays(-1), events.Max(e => e.End).AddDays(1), "id,iCalUId", token))
                .Where(o => o.ICalUId is not null).ToLookup(o => o.ICalUId, o => o.Id);
            foreach (var e in events)
            {
                if (originals[e.SharedId].FirstOrDefault() is { } id) found[e.Id] = new EventOrigin(events.Key, id);
            }
        });
        return found;
    }

    private async Task<bool> CanEditCalendarAsync(string mail, CancellationToken ct)
    {
        if (_editable.TryGetValue(mail, out var known)) return known;
        try
        {
            var calendar = await SendAsync<GraphCalendar>(HttpMethod.Get, $"users/{Uri.EscapeDataString(mail)}/calendar?$select=canEdit", null, ct);
            return _editable[mail] = calendar.CanEdit == true;
        }
        // 共有されていないか、組織の外の人
        catch (GraphException ex) when (ex.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
        {
            return _editable[mail] = false;
        }
    }

    public async Task<IReadOnlyList<ScheduleEvent>> GetFreeBusyAsync(
        string mail, DateTime startUtc, DateTime endUtc, CancellationToken ct)
    {
        var page = await SendAsync<GraphPage<GraphSchedule>>(HttpMethod.Post, "me/calendar/getSchedule", new
        {
            schedules = new[] { mail },
            startTime = ToGraphTime(startUtc),
            endTime = ToGraphTime(endUtc),
            availabilityViewInterval = 60,
        }, ct, ("Prefer", "outlook.timezone=\"UTC\""));

        var schedule = page.Value.FirstOrDefault();
        if (schedule?.Error is { } error)
        {
            throw new HttpRequestException($"空き時間を取得できませんでした。{error.Message}（{error.ResponseCode}）");
        }

        // 空き時間には ID が無い。別の日に取り直しても同じ予定だと分かるよう、内容から作る
        return [.. (schedule?.ScheduleItems ?? [])
            .GroupBy(i => $"{mail}|{i.Start.DateTime}|{i.End.DateTime}|{i.Subject}")
            .SelectMany(g => g.Select((item, n) => new ScheduleEvent
            {
                Id = $"{g.Key}|{n}",
                Start = Parse(item.Start),
                End = Parse(item.End),
                Title = item.Subject,
                Location = NullIfEmpty(item.Location),
                IsPrivate = item.IsPrivate == true,
                Status = ToStatus(item.Status),
                IsDetailed = false,
            }))];
    }

    public async Task RespondAsync(string eventId, bool accept, string? comment, CancellationToken ct)
    {
        var url = $"{EventUrl(eventId)}/{(accept ? "accept" : "decline")}";
        try
        {
            await SendAsync(HttpMethod.Post, url, new { comment = comment ?? "", sendResponse = true }, ct);
        }
        // 主催者が返信を求めていない会議では、返信を送ろうとすると断られる
        catch (GraphException ex) when (ex.Status == HttpStatusCode.BadRequest
            && ex.Message.Contains("hasn't requested a response", StringComparison.OrdinalIgnoreCase))
        {
            await SendAsync(HttpMethod.Post, url, new { sendResponse = false }, ct);
        }
    }

    public Task CreateAsync(EventDraft draft, string requestId, CancellationToken ct)
    {
        var body = ToBody(new EventChanges
        {
            Title = draft.Title,
            Body = draft.Body,
            Location = draft.Location,
            Period = new(draft.IsAllDay, draft.Start, draft.End),
            Attendees = draft.Attendees,
        });
        body["transactionId"] = requestId;
        return SendAsync(HttpMethod.Post, "me/events", body, ct);
    }

    public Task UpdateAsync(ScheduleEvent e, EventChanges changes, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, e.Original is { } original
            ? $"users/{Uri.EscapeDataString(original.Mailbox)}/events/{Uri.EscapeDataString(original.EventId)}"
            : EventUrl(e.Id), ToBody(changes), ct);

    private Dictionary<string, object> ToBody(EventChanges changes)
    {
        var body = new Dictionary<string, object>();
        if (changes.Title is { } title) body["subject"] = title;
        if (changes.Body is { } text) body["body"] = new { contentType = "text", content = text };
        if (changes.Location is { } location) body["location"] = new { displayName = location };
        if (changes.Period is { } period)
        {
            body["isAllDay"] = period.IsAllDay;
            // 終日の予定を UTC で送ると、日本では 9:00 から翌日 9:00 までの予定になってしまう
            body["start"] = ToGraphTime(period.Start, period.IsAllDay ? zone.Id : "UTC");
            body["end"] = ToGraphTime(period.End, period.IsAllDay ? zone.Id : "UTC");
        }
        if (changes.Attendees is { } attendees)
        {
            // 一覧は丸ごと置き換わるので、任意の参加者や会議室の区別も送り返す
            body["attendees"] = attendees.Select(a => new
            {
                type = a.Role switch
                {
                    AttendeeRole.Optional => "optional",
                    AttendeeRole.Resource => "resource",
                    _ => "required",
                },
                emailAddress = new { address = a.Mail, name = a.Name },
            });
        }
        return body;
    }

    public Task CancelAsync(string eventId, string? comment, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"{EventUrl(eventId)}/cancel", new { comment = comment ?? "" }, ct);

    public Task DeleteAsync(string eventId, CancellationToken ct) =>
        SendAsync(HttpMethod.Delete, EventUrl(eventId), null, ct);

    private static string EventUrl(string eventId) => $"me/events/{Uri.EscapeDataString(eventId)}";

    private async Task<T> SendAsync<T>(
        HttpMethod method, string url, object? body, CancellationToken ct, params (string Name, string Value)[] headers)
    {
        using var response = await SendAsync(method, url, body, ct, headers);
        return await response.Content.ReadFromJsonAsync<T>(Json, ct) ?? throw new HttpRequestException("サーバーの応答が空でした。");
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string url, object? body, CancellationToken ct, params (string Name, string Value)[] headers)
    {
        // 続きの URL はサーバーから受け取る。別のサーバーへトークンを送らないよう、行き先を確かめる
        var uri = new Uri(new Uri(Root), url);
        if (uri.GetLeftPart(UriPartial.Authority) != new Uri(Root).GetLeftPart(UriPartial.Authority))
        {
            throw new HttpRequestException("サーバーから想定外の URL が返されました。");
        }

        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(ct));
        foreach (var (name, value) in headers) request.Headers.Add(name, value);
        if (body is not null) request.Content = JsonContent.Create(body, options: Json);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException("サーバーから応答がありませんでした。");
        }
        catch (HttpRequestException ex)
        {
            throw new HttpRequestException($"サーバーに接続できませんでした。{ex.Message}", ex);
        }
        if (response.IsSuccessStatusCode) return response;

        using (response)
        {
            throw await CreateExceptionAsync(response, ct);
        }
    }

    private static async Task<Exception> CreateExceptionAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var after = response.Headers.RetryAfter;
            var wait = after?.Delta ?? (after?.Date is { } date ? date - DateTimeOffset.UtcNow : DefaultRetryAfter);
            return new CalendarThrottledException(wait > TimeSpan.Zero ? wait : TimeSpan.Zero);
        }
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            return new CalendarSignInRequiredException("サインインの有効期限が切れました。");
        }

        GraphError? error = null;
        try
        {
            error = (await response.Content.ReadFromJsonAsync<GraphErrorBody>(Json, ct))?.Error;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // 途中の機器が返したエラーは JSON とは限らない
        }
        return new GraphException(response.StatusCode, $"{error?.Message ?? response.ReasonPhrase}（{(int)response.StatusCode} {error?.Code}）");
    }

    internal static UserInfo ToUserInfo(GraphUser user)
    {
        var mail = NullIfEmpty(user.Mail) ?? user.UserPrincipalName ?? "";
        return new UserInfo(user.Id, NullIfEmpty(user.DisplayName) ?? mail, mail);
    }

    private ScheduleEvent ToEvent(GraphEvent e)
    {
        var organizer = e.Organizer?.EmailAddress;
        return new ScheduleEvent
        {
            Id = e.Id,
            Start = e.IsAllDay ? ToDate(Parse(e.Start)) : Parse(e.Start),
            End = e.IsAllDay ? ToDate(Parse(e.End)) : Parse(e.End),
            IsAllDay = e.IsAllDay,
            Title = e.Subject,
            Location = NullIfEmpty(e.Location?.DisplayName),
            Body = NullIfEmpty(e.Body?.Content?.Trim()),
            Attendees = [.. (e.Attendees ?? [])
                .Where(a => a.EmailAddress is not null
                    && !(a.EmailAddress.Address is { } mail && mail.Equals(organizer?.Address, StringComparison.OrdinalIgnoreCase)))
                .Select(ToAttendee)],
            Organizer = NullIfEmpty(organizer?.Name) ?? NullIfEmpty(organizer?.Address),
            OrganizerMail = NullIfEmpty(organizer?.Address),
            SharedId = NullIfEmpty(e.ICalUId),
            IsOrganizer = e.IsOrganizer,
            Response = e.ResponseStatus?.Response switch
            {
                "notResponded" => ResponseStatus.NotResponded,
                "accepted" => ResponseStatus.Accepted,
                "tentativelyAccepted" => ResponseStatus.Tentative,
                "declined" => ResponseStatus.Declined,
                _ => ResponseStatus.None,
            },
            IsOnlineMeeting = e.IsOnlineMeeting,
            IsRecurring = e.Type is "occurrence" or "exception",
            IsPrivate = e.Sensitivity == "private",
            Status = ToStatus(e.ShowAs),
        };
    }

    private static Attendee ToAttendee(GraphAttendee attendee)
    {
        var mail = attendee.EmailAddress!.Address ?? "";
        return new Attendee(NullIfEmpty(attendee.EmailAddress.Name) ?? mail, mail)
        {
            Role = attendee.Type switch
            {
                "optional" => AttendeeRole.Optional,
                "resource" => AttendeeRole.Resource,
                _ => AttendeeRole.Required,
            },
        };
    }

    private static BusyStatus ToStatus(string? status) => status switch
    {
        "free" => BusyStatus.Free,
        "tentative" => BusyStatus.Tentative,
        "busy" => BusyStatus.Busy,
        "oof" => BusyStatus.OutOfOffice,
        "workingElsewhere" => BusyStatus.WorkingElsewhere,
        _ => BusyStatus.Unknown,
    };

    // 終日の予定は 0:00 で届く。そうでなければ UTC に直された時刻なので、元の日付に戻す
    private DateTime ToDate(DateTime time) =>
        time.TimeOfDay == TimeSpan.Zero ? time : TimeZoneInfo.ConvertTimeFromUtc(time, zone).Date;

    private static DateTime Parse(GraphTime time) => DateTime.Parse(time.DateTime, CultureInfo.InvariantCulture);

    private static object ToGraphTime(DateTime time, string timeZone = "UTC") => new { dateTime = Format(time), timeZone };

    private static string Format(DateTime time) => time.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    private static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}

internal sealed class GraphException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}
