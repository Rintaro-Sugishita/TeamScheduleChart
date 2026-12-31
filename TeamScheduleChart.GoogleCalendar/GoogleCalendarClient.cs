using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using TeamScheduleChart.Core;

namespace TeamScheduleChart.GoogleCalendar;

/// <summary>Google カレンダー。読み取りだけを行う。利用者の ID には、カレンダーの ID（本人のものはメールアドレス）を使う。</summary>
/// <param name="getToken">要求ごとに呼び、有効なアクセストークンを受け取る。</param>
public sealed partial class GoogleCalendarClient(HttpClient http, Func<CancellationToken, Task<string>> getToken) : ICalendarClient
{
    private const string Root = "https://www.googleapis.com/calendar/v3/";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromSeconds(5);

    public async Task<UserInfo> GetMeAsync(CancellationToken ct) =>
        ToUserInfo(await SendAsync<CalendarInfo>(HttpMethod.Get, "calendars/primary", null, ct));

    /// <summary>自分の一覧にあるカレンダーを名前で探す。一覧に無い人は、メールアドレスで指定できる。</summary>
    public async Task<IReadOnlyList<UserInfo>> SearchUsersAsync(string query, CancellationToken ct)
    {
        var found = new List<UserInfo>();
        string? next = null;
        do
        {
            var page = await SendAsync<CalendarPage>(HttpMethod.Get, "users/me/calendarList?maxResults=250" + PageOf(next), null, ct);
            found.AddRange((page.Items ?? []).Select(ToUserInfo).Where(u =>
                u.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) || u.Mail.Contains(query, StringComparison.OrdinalIgnoreCase)));
            next = page.NextPageToken;
        }
        while (next is not null);

        if (query.Split('@') is [{ Length: > 0 } name, { Length: > 0 }] && !query.Any(char.IsWhiteSpace)
            && !found.Any(u => u.Mail.Equals(query, StringComparison.OrdinalIgnoreCase)))
        {
            found.Add(new UserInfo(query.ToLowerInvariant(), name, query));
        }
        return found;
    }

    public async Task<IReadOnlyList<ScheduleEvent>> GetDetailsAsync(
        string userId, DateTime startUtc, DateTime endUtc, CancellationToken ct)
    {
        var events = new List<ScheduleEvent>();
        // 定期的な予定は、1 回ごとに分けて受け取る
        var url = $"calendars/{Uri.EscapeDataString(userId)}/events"
            + $"?singleEvents=true&timeZone=UTC&maxResults=2500&timeMin={Format(startUtc)}&timeMax={Format(endUtc)}";
        string? next = null;
        try
        {
            do
            {
                var page = await SendAsync<EventPage>(HttpMethod.Get, url + PageOf(next), null, ct);
                if (page.AccessRole is "freeBusyReader" or "none") throw new CalendarAccessDeniedException("予定の内容は共有されていません。");
                events.AddRange((page.Items ?? [])
                    // 勤務場所は予定ではなく、毎日入っていて邪魔になる
                    .Where(e => e.Status != "cancelled" && e.EventType != "workingLocation")
                    .Select(ToEvent));
                next = page.NextPageToken;
            }
            while (next is not null);
        }
        catch (GoogleApiException ex) when (ex.Status == HttpStatusCode.NotFound || ex.Reason == "forbidden")
        {
            throw new CalendarAccessDeniedException(ex.Message);
        }
        return events;
    }

    public async Task<IReadOnlyList<ScheduleEvent>> GetFreeBusyAsync(
        string mail, DateTime startUtc, DateTime endUtc, CancellationToken ct)
    {
        var response = await SendAsync<FreeBusyResponse>(HttpMethod.Post, "freeBusy", new
        {
            timeMin = Format(startUtc),
            timeMax = Format(endUtc),
            items = new[] { new { id = mail } },
        }, ct);
        var calendar = response.Calendars?.Values.FirstOrDefault();
        if (calendar?.Errors is [var error, ..])
        {
            throw new HttpRequestException(error.Reason == "notFound"
                ? "カレンダーが見つからないか、自分に共有されていません。"
                : $"空き時間を取得できませんでした。（{error.Reason}）");
        }
        return [.. (calendar?.Busy ?? []).Select(b => new ScheduleEvent
        {
            Id = $"{mail}|{b.Start.UtcDateTime:O}|{b.End.UtcDateTime:O}",
            Start = b.Start.UtcDateTime,
            End = b.End.UtcDateTime,
            IsDetailed = false,
        })];
    }

    public Task RespondAsync(string eventId, bool accept, string? comment, CancellationToken ct) => throw ReadOnly();
    public Task CreateAsync(EventDraft draft, string requestId, CancellationToken ct) => throw ReadOnly();
    public Task UpdateAsync(ScheduleEvent e, EventChanges changes, CancellationToken ct) => throw ReadOnly();
    public Task CancelAsync(string eventId, string? comment, CancellationToken ct) => throw ReadOnly();
    public Task DeleteAsync(string eventId, CancellationToken ct) => throw ReadOnly();

    private static NotSupportedException ReadOnly() => new("Google カレンダーの予定は変更できません。");

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, Root + url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(ct));
        if (body is not null) request.Content = JsonContent.Create(body, options: Json);
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) throw await CreateExceptionAsync(response, ct);
            return await response.Content.ReadFromJsonAsync<T>(Json, ct) ?? throw new HttpRequestException("サーバーの応答が空でした。");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException("サーバーから応答がありませんでした。");
        }
        catch (HttpRequestException ex) when (ex.InnerException is not null)
        {
            throw new HttpRequestException($"サーバーに接続できませんでした。{ex.Message}", ex);
        }
    }

    private static async Task<Exception> CreateExceptionAsync(HttpResponseMessage response, CancellationToken ct)
    {
        GoogleError? error = null;
        try
        {
            error = (await response.Content.ReadFromJsonAsync<GoogleErrorBody>(Json, ct))?.Error;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // 途中の機器が返したエラーは JSON とは限らない
        }
        var reason = error?.Errors?.FirstOrDefault()?.Reason;
        // 要求数の制限は、403 でも届く
        if (response.StatusCode == HttpStatusCode.TooManyRequests || reason is "rateLimitExceeded" or "userRateLimitExceeded")
        {
            return new CalendarThrottledException(response.Headers.RetryAfter?.Delta ?? DefaultRetryAfter);
        }
        if (response.StatusCode == HttpStatusCode.Unauthorized) return new CalendarSignInRequiredException("サインインの有効期限が切れました。");
        if (reason == "insufficientPermissions") return new CalendarSignInRequiredException(GoogleSignInError.ScopeMissing);

        var message = reason == "accessNotConfigured"
            ? "Google Cloud のプロジェクトで、Google Calendar API が有効になっていません。有効にしてから数分待ち、もう一度接続してください。"
            : error?.Message ?? response.ReasonPhrase;
        return new GoogleApiException(response.StatusCode, reason, $"{message}（{(int)response.StatusCode} {reason}）");
    }

    private static UserInfo ToUserInfo(CalendarInfo c) =>
        new(c.Id, NullIfEmpty(c.SummaryOverride) ?? NullIfEmpty(c.Summary) ?? c.Id, c.Id);

    private static ScheduleEvent ToEvent(GoogleEvent e)
    {
        var attendees = e.Attendees ?? [];
        var response = attendees.FirstOrDefault(a => a.Self)?.ResponseStatus switch
        {
            "needsAction" => ResponseStatus.NotResponded,
            "accepted" => ResponseStatus.Accepted,
            "tentative" => ResponseStatus.Tentative,
            "declined" => ResponseStatus.Declined,
            _ => ResponseStatus.None,
        };
        return new ScheduleEvent
        {
            Id = e.Id,
            Start = ToTime(e.Start),
            End = ToTime(e.End),
            IsAllDay = e.Start.Date is not null,
            Title = e.Summary,
            Location = NullIfEmpty(e.Location) ?? e.HangoutLink,
            Body = ToText(e.Description),
            Attendees = [.. attendees.Where(a => !a.Organizer).Select(a => new Attendee(NameOf(a) ?? "", a.Email ?? "")
            {
                Role = a.Resource ? AttendeeRole.Resource : a.Optional ? AttendeeRole.Optional : AttendeeRole.Required,
            })],
            Organizer = e.Organizer is { } organizer ? NameOf(organizer) : null,
            OrganizerMail = e.Organizer?.Email,
            SharedId = e.ICalUid,
            // 参加者がいなければ、ほかのカレンダーから写した予定などでも招待ではない
            IsOrganizer = e.Organizer?.Self == true || attendees.Count == 0,
            Response = response,
            IsOnlineMeeting = e.HangoutLink is not null,
            IsRecurring = e.RecurringEventId is not null,
            IsPrivate = e.Visibility is "private" or "confidential",
            Status = e.EventType == "outOfOffice" ? BusyStatus.OutOfOffice
                : e.Transparency == "transparent" || response == ResponseStatus.Declined ? BusyStatus.Free
                : e.Status == "tentative" || response is ResponseStatus.NotResponded or ResponseStatus.Tentative ? BusyStatus.Tentative
                : BusyStatus.Busy,
        };
    }

    private static string? NameOf(GooglePerson person) => NullIfEmpty(person.DisplayName) ?? NullIfEmpty(person.Email);

    private static DateTime ToTime(GoogleTime time) =>
        time.Date?.ToDateTime(TimeOnly.MinValue) ?? time.DateTime?.UtcDateTime ?? throw new HttpRequestException("予定の時刻を読み取れませんでした。");

    /// <summary>内容は HTML のことがあるので、文字だけにする。</summary>
    private static string? ToText(string? html)
    {
        if (html is null) return null;
        var text = AnyTag().Replace(LineBreakTag().Replace(html, "\n"), "");
        return NullIfEmpty(WebUtility.HtmlDecode(text).Trim());
    }

    [GeneratedRegex(@"<br\s*/?>|</(p|div|li|ul|ol|h\d)>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreakTag();

    // 「a < b」のような文字まで消さないよう、タグの形をしたものに限る
    [GeneratedRegex(@"</?[a-z][^<>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex AnyTag();

    private static string PageOf(string? token) => token is null ? "" : $"&pageToken={Uri.EscapeDataString(token)}";

    private static string Format(DateTime utc) => utc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}

internal sealed class GoogleApiException(HttpStatusCode status, string? reason, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
    public string? Reason { get; } = reason;
}
