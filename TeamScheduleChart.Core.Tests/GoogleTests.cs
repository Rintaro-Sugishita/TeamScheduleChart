using System.Net;
using TeamScheduleChart.GoogleCalendar;

namespace TeamScheduleChart.Core.Tests;

/// <summary>Google Calendar API の応答をまねるサーバーで、送る要求と読み取りを確かめる。</summary>
public class GoogleTests
{
    private static readonly DateTime From = new(2026, 12, 13, 15, 0, 0);

    private readonly FakeServer _server = new();
    private readonly GoogleCalendarClient _client;

    public GoogleTests() => _client = new GoogleCalendarClient(new HttpClient(_server), _ => Task.FromResult("token"));

    private Task<IReadOnlyList<ScheduleEvent>> Read() => _client.GetDetailsAsync("me@example.com", From, From.AddDays(7), default);

    [Fact]
    public async Task 詳細取得は続きのページも読み_項目を写す()
    {
        _server.Reply("""
            {"accessRole":"owner","nextPageToken":"p=2","items":[
              {"id":"a_1","status":"confirmed","summary":"定例","description":"<p>議題</p>1 &lt; 2<br><a href=\"x\">資料</a>","recurringEventId":"a","iCalUID":"u1",
               "hangoutLink":"https://meet.example.com/x","start":{"dateTime":"2026-12-14T01:00:00Z"},"end":{"dateTime":"2026-12-14T11:00:00+09:00"},
               "organizer":{"email":"sato@example.com","displayName":"佐藤"},
               "attendees":[{"email":"sato@example.com","organizer":true,"responseStatus":"accepted"},{"email":"me@example.com","self":true,"responseStatus":"needsAction"},
                            {"email":"room@example.com","resource":true},{"email":"suzuki@example.com","displayName":"鈴木","optional":true}]},
              {"id":"w","eventType":"workingLocation","summary":"自宅","start":{"date":"2026-12-14"},"end":{"date":"2026-12-15"}},
              {"id":"c","status":"cancelled","start":{"date":"2026-12-14"},"end":{"date":"2026-12-15"}}]}
            """);
        _server.Reply("""
            {"items":[{"id":"b","summary":"旅行","visibility":"private","transparency":"transparent","organizer":{"email":"me@example.com","self":true},
              "start":{"date":"2026-12-14"},"end":{"date":"2026-12-16"}}]}
            """);

        var events = await Read();

        Assert.Equal(["a_1", "b"], events.Select(e => e.Id));
        var e = events[0];
        Assert.Equal((new DateTime(2026, 12, 14, 1, 0, 0), new DateTime(2026, 12, 14, 2, 0, 0)), (e.Start, e.End));
        Assert.Equal(("定例", "議題\n1 < 2\n資料", "佐藤", "https://meet.example.com/x"), (e.Title, e.Body, e.Organizer, e.Location));
        Assert.Equal((false, true, true), (e.IsOrganizer, e.IsRecurring, e.IsOnlineMeeting));
        Assert.Equal((ResponseStatus.NotResponded, BusyStatus.Tentative), (e.Response, e.Status));
        Assert.Equal([AttendeeRole.Required, AttendeeRole.Resource, AttendeeRole.Optional], e.Attendees.Select(a => a.Role));

        var allDay = events[1];
        Assert.Equal((new DateTime(2026, 12, 14), new DateTime(2026, 12, 16)), (allDay.Start, allDay.End));
        Assert.True(allDay is { IsAllDay: true, IsPrivate: true, IsOrganizer: true, Status: BusyStatus.Free });

        Assert.StartsWith("https://www.googleapis.com/calendar/v3/calendars/me%40example.com/events?singleEvents=true&", _server.Requests[0].Url);
        Assert.Contains("timeMin=2026-12-13T15:00:00Z&timeMax=2026-12-20T15:00:00Z", _server.Requests[0].Url);
        Assert.EndsWith("&pageToken=p%3D2", _server.Requests[1].Url);
        Assert.Contains("Bearer token", _server.Requests[0].Headers);
    }

    [Theory]
    [InlineData("transparent", "confirmed", "accepted", "default", BusyStatus.Free)]
    [InlineData("opaque", "confirmed", "declined", "default", BusyStatus.Free)]
    [InlineData("opaque", "tentative", "accepted", "default", BusyStatus.Tentative)]
    [InlineData("opaque", "confirmed", "accepted", "outOfOffice", BusyStatus.OutOfOffice)]
    [InlineData("opaque", "confirmed", "accepted", "focusTime", BusyStatus.Busy)]
    public async Task 予定の状態を決める(string transparency, string status, string response, string type, BusyStatus expected)
    {
        _server.Reply($$"""
            {"items":[{"id":"a","status":"{{status}}","transparency":"{{transparency}}","eventType":"{{type}}","attendees":[{"self":true,"responseStatus":"{{response}}"} ],
              "start":{"dateTime":"2026-12-14T01:00:00Z"},"end":{"dateTime":"2026-12-14T02:00:00Z"} } ]}
            """);
        Assert.Equal(expected, Assert.Single(await Read()).Status);
    }

    [Theory]
    [InlineData("""{"accessRole":"freeBusyReader","items":[]}""", HttpStatusCode.OK)]
    [InlineData("""{"error":{"message":"Not Found","errors":[{"reason":"notFound"}]}}""", HttpStatusCode.NotFound)]
    [InlineData("""{"error":{"message":"Forbidden","errors":[{"reason":"forbidden"}]}}""", HttpStatusCode.Forbidden)]
    public async Task 内容が共有されていなければ空き時間取得に切り替わる(string reply, HttpStatusCode status)
    {
        _server.Reply(reply, status);
        _server.Reply("""{"calendars":{"sato@example.com":{"busy":[{"start":"2026-12-14T01:00:00Z","end":"2026-12-14T02:00:00Z"}]}}}""");
        var service = new ScheduleService(_client, "me@example.com", new FakeTime(new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero)));

        var result = await service.GetAsync(new TeamMember { UserId = "sato@example.com", Mail = "sato@example.com" },
            new(2026, 12, 14), new(2026, 12, 15), false, default);

        Assert.Equal((null, true), (result.Error, result.IsLimited));
        Assert.Equal(("予定あり", new DateTime(2026, 12, 14, 10, 0, 0)), (result.Events[0].DisplayTitle, result.Events[0].Start));
        Assert.Equal("sato@example.com", (string?)_server.Requests[1].Body!["items"]![0]!["id"]);
    }

    [Fact]
    public async Task 共有されていないカレンダーは理由を伝える()
    {
        _server.Reply("""{"calendars":{"x@example.com":{"errors":[{"domain":"global","reason":"notFound"}],"busy":[]}}}""");
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => _client.GetFreeBusyAsync("x@example.com", From, From.AddDays(1), default));
        Assert.Contains("共有されていません", ex.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "rateLimitExceeded", typeof(CalendarThrottledException), "")]
    [InlineData(HttpStatusCode.Forbidden, "userRateLimitExceeded", typeof(CalendarThrottledException), "")]
    [InlineData(HttpStatusCode.Unauthorized, "authError", typeof(CalendarSignInRequiredException), "期限")]
    [InlineData(HttpStatusCode.Forbidden, "insufficientPermissions", typeof(CalendarSignInRequiredException), "チェックを入れて")]
    [InlineData(HttpStatusCode.Forbidden, "accessNotConfigured", null, "Google Calendar API が有効になっていません")]
    public async Task エラーの理由を見分ける(HttpStatusCode status, string reason, Type? type, string message)
    {
        _server.Reply($$$"""{"error":{"message":"m","errors":[{"reason":"{{{reason}}}"}]}}""", status);
        var ex = await Assert.ThrowsAnyAsync<Exception>(Read);
        if (type is null) Assert.IsNotType<CalendarAccessDeniedException>(ex);
        else Assert.IsType(type, ex);
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public async Task 自分の一覧のカレンダーを名前で探し_無ければメールアドレスを使う()
    {
        const string Calendars = """
            {"items":[{"id":"me@example.com","summary":"me@example.com"},{"id":"abc@group.calendar.google.com","summary":"x","summaryOverride":"家族"}]}
            """;
        _server.Reply(Calendars);
        Assert.Equal([new UserInfo("abc@group.calendar.google.com", "家族", "abc@group.calendar.google.com")], await _client.SearchUsersAsync("家", default));
        _server.Reply(Calendars);
        Assert.Equal([new UserInfo("sato@example.com", "Sato", "Sato@example.com")], await _client.SearchUsersAsync("Sato@example.com", default));
        _server.Reply(Calendars);
        Assert.Single(await _client.SearchUsersAsync("me@example.com", default));
    }

    [Fact]
    public async Task サインインして接続し_予定は変更させない()
    {
        var settings = new AppSettings { Provider = "google", Connections = { ["google"] = new() { ["ClientId"] = "1.apps.googleusercontent.com" } } };
        var signIn = new FakeSignIn();
        var connector = new CalendarConnector([new GoogleCalendarProvider(new HttpClient(_server), (_, _) => signIn)], settings);
        Assert.Equal(ConnectionState.NotConfigured, (await connector.ConnectAsync(true, default)).State);

        settings.Connections["google"]["ClientSecret"] = "s";
        Assert.Equal(ConnectionState.SignInRequired, (await connector.ConnectAsync(false, default)).State);
        Assert.Equal(0, signIn.Interactive);

        _server.Reply("""{"id":"me@example.com","summary":"自分"}""");
        var c = await connector.ConnectAsync(true, default);
        Assert.Equal((ConnectionState.Connected, true, new UserInfo("me@example.com", "自分", "me@example.com")), (c.State, c.IsReadOnly, c.Me));
        Assert.Equal(1, signIn.Interactive);
        Assert.Null(connector.ApprovalRequest);

        // 引き継いだサインインが切れていたら、サインインし直させる
        _server.Reply("", HttpStatusCode.Unauthorized);
        _server.Reply("""{"id":"me@example.com","summary":"自分"}""");
        Assert.Equal(ConnectionState.Connected, (await connector.ConnectAsync(true, default)).State);
        Assert.Equal(2, signIn.Interactive);
    }

    private sealed class FakeSignIn : IGoogleSignIn
    {
        public int Interactive { get; private set; }

        public Task<bool> TrySilentAsync(CancellationToken ct) => Task.FromResult(Interactive > 0);
        public Task<string> GetTokenAsync(CancellationToken ct) => Task.FromResult("token");
        public Task SignOutAsync() => Task.CompletedTask;

        public Task SignInAsync(CancellationToken ct)
        {
            Interactive++;
            return Task.CompletedTask;
        }
    }
}
