using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using TeamScheduleChart.Core;

namespace TeamScheduleChart.Ics;

/// <summary>.ics の URL から予定を読む。利用者の ID には、その URL を使う。</summary>
/// <param name="myUrl">自分の予定表の URL。</param>
public sealed class IcsCalendarClient(HttpClient http, string myUrl, TimeZoneInfo zone) : ICalendarClient
{
    private sealed record Loaded(CalendarFile File, EntityTagHeaderValue? Tag, DateTimeOffset? Modified);

    private readonly ConcurrentDictionary<string, Loaded> _files = new();

    /// <summary>取得に使う URL に直す。URL でなければ null。</summary>
    internal static string? Normalize(string? text)
    {
        text = text?.Trim() ?? "";
        // webcal は、予定表アプリで開かせるための印。中身は https と同じ
        if (text.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) text = "https" + text["webcal".Length..];
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" ? uri.AbsoluteUri : null;
    }

    public UserLookup CalendarLookup => UserLookup.Url;

    public Task<UserInfo> GetMeAsync(CancellationToken ct) => GetInfoAsync(myUrl, ct);

    public async Task<IReadOnlyList<UserInfo>> SearchCalendarsAsync(string query, CancellationToken ct) =>
        Normalize(query) is { } url ? [await GetInfoAsync(url, ct)] : [];

    private async Task<UserInfo> GetInfoAsync(string url, CancellationToken ct) =>
        new(url, (await LoadAsync(url, ct)).Name ?? new Uri(url).Host, "");

    public async Task<IReadOnlyList<ScheduleEvent>> GetDetailsAsync(string userId, DateTime startUtc, DateTime endUtc, CancellationToken ct)
    {
        var file = await LoadAsync(userId, ct);
        // 繰り返しの多い予定表では時間がかかるので、画面を止めない
        return await Task.Run(() => file.GetEvents(startUtc, endUtc, ct), ct);
    }

    /// <summary>期間を選んで読む方法が無いので、毎回全体を読む。変わっていなければ、前に読んだものを使う。</summary>
    private async Task<CalendarFile> LoadAsync(string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        var known = _files.GetValueOrDefault(url);
        if (known?.Tag is { } tag) request.Headers.IfNoneMatch.Add(tag);
        else if (known?.Modified is { } modified) request.Headers.IfModifiedSince = modified;
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.NotModified && known is not null) return known.File;
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new CalendarThrottledException(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(10));
            }
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
                    ? $"予定表を読めませんでした。URL が正しいか、公開が続いているかを確かめてください。（{(int)response.StatusCode}）"
                    : $"予定表を読めませんでした。（{(int)response.StatusCode} {response.ReasonPhrase}）");
            }
            var text = await response.Content.ReadAsStringAsync(ct);
            var file = await Task.Run(() => CalendarFile.Parse(text, zone), ct);
            _files[url] = new Loaded(file, response.Headers.ETag, response.Content.Headers.LastModified);
            return file;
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

    // 見るだけなので、参加者を探すことも、空き時間取得に切り替えることも無い
    public Task<IReadOnlyList<UserInfo>> SearchUsersAsync(string query, CancellationToken ct) => throw ReadOnly();
    public Task<IReadOnlyList<ScheduleEvent>> GetFreeBusyAsync(string mail, DateTime startUtc, DateTime endUtc, CancellationToken ct) => throw ReadOnly();
    public Task RespondAsync(string eventId, bool accept, string? comment, CancellationToken ct) => throw ReadOnly();
    public Task CreateAsync(EventDraft draft, string requestId, CancellationToken ct) => throw ReadOnly();
    public Task UpdateAsync(ScheduleEvent e, EventChanges changes, CancellationToken ct) => throw ReadOnly();
    public Task CancelAsync(string eventId, string? comment, CancellationToken ct) => throw ReadOnly();
    public Task DeleteAsync(string eventId, CancellationToken ct) => throw ReadOnly();

    private static NotSupportedException ReadOnly() => new("iCalendar の予定は変更できません。");
}
