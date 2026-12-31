using System.Net;
using TeamScheduleChart.Graph;

namespace TeamScheduleChart.Core.Tests;

/// <summary>Graph の応答をまねるサーバーで、送る要求と読み取りを確かめる。</summary>
public class GraphTests
{
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time");
    private static readonly DateTime From = new(2026, 12, 13, 15, 0, 0);

    private readonly FakeServer _graph = new();
    private readonly GraphCalendarClient _client;
    private IReadOnlyList<string> _scopes = [];

    private static ScheduleEvent Event(string id) => new() { Id = id, Start = new(2026, 12, 14, 1, 0, 0), End = new(2026, 12, 14, 2, 0, 0) };

    public GraphTests() => _client = new GraphCalendarClient(new HttpClient(_graph), _ => Task.FromResult("token"), Tokyo);

    private const string Meeting = """
        {"id":"AAMk/1+2=","subject":"定例","type":"occurrence","sensitivity":"normal","showAs":"tentative","isAllDay":false,
         "body":{"contentType":"text","content":"議題\r\n\r\n"},"location":{"displayName":"会議室 A"},"isOnlineMeeting":true,
         "start":{"dateTime":"2026-12-14T01:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"2026-12-14T02:00:00.0000000","timeZone":"UTC"},
         "organizer":{"emailAddress":{"name":"佐藤","address":"sato@example.com"}},"isOrganizer":false,
         "iCalUId":"uid-1","responseStatus":{"response":"notResponded","time":"0001-01-01T00:00:00Z"},
         "attendees":[{"type":"required","emailAddress":{"name":"佐藤","address":"Sato@example.com"}},
                      {"type":"optional","emailAddress":{"name":"鈴木","address":"suzuki@example.com"}},
                      {"type":"resource","emailAddress":{"name":"会議室 A","address":"room-a@example.com"}}]}
        """;

    [Fact]
    public async Task 詳細取得は続きのページも読み_項目を写す()
    {
        _graph.Reply($$"""{"value":[{{Meeting}}],"@odata.nextLink":"https://graph.microsoft.com/v1.0/next?$skip=1"}""");
        _graph.Reply("""
            {"value":[{"id":"b","subject":null,"isAllDay":true,"isOrganizer":true,"showAs":"oof","sensitivity":"private","type":"singleInstance",
              "start":{"dateTime":"2026-12-14T00:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"2026-12-16T00:00:00.0000000","timeZone":"UTC"},
              "body":{"content":""},"location":{"displayName":""},"attendees":[]}]}
            """);

        var events = await _client.GetDetailsAsync("user 1", From, From.AddDays(1), default);

        Assert.Equal(2, events.Count);
        var e = events[0];
        Assert.Equal(("定例", "会議室 A", "議題", "佐藤"), (e.Title, e.Location, e.Body, e.Organizer));
        Assert.Equal(new DateTime(2026, 12, 14, 1, 0, 0), e.Start);
        Assert.Equal((ResponseStatus.NotResponded, BusyStatus.Tentative, true, true), (e.Response, e.Status, e.IsRecurring, e.IsOnlineMeeting));
        Assert.Equal(("sato@example.com", "uid-1"), (e.OrganizerMail, e.SharedId));
        // 主催者は参加者に含めない
        Assert.Equal([AttendeeRole.Optional, AttendeeRole.Resource], e.Attendees.Select(a => a.Role));

        var allDay = events[1];
        Assert.Equal((new DateTime(2026, 12, 14), new DateTime(2026, 12, 16)), (allDay.Start, allDay.End));
        Assert.True(allDay is { IsAllDay: true, IsPrivate: true, IsOrganizer: true, Status: BusyStatus.OutOfOffice, Body: null, Location: null });

        var first = _graph.Requests[0];
        Assert.StartsWith("https://graph.microsoft.com/v1.0/users/user%201/calendar/calendarView?startDateTime=2026-12-13T15:00:00Z&endDateTime=2026-12-14T15:00:00Z&", first.Url);
        Assert.Contains("outlook.timezone=\"UTC\"", first.Headers);
        Assert.Contains("outlook.body-content-type=\"text\"", first.Headers);
        Assert.Contains("Bearer token", first.Headers);
    }

    [Fact]
    public async Task 終日の予定がUTCに直されて届いても日付を保つ()
    {
        _graph.Reply("""
            {"value":[{"id":"b","isAllDay":true,"start":{"dateTime":"2026-12-13T15:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"2026-12-14T15:00:00.0000000","timeZone":"UTC"}}]}
            """);
        var e = Assert.Single(await _client.GetDetailsAsync("u", From, From.AddDays(1), default));
        Assert.Equal((new DateTime(2026, 12, 14), new DateTime(2026, 12, 15)), (e.Start, e.End));
    }

    [Fact]
    public async Task 別のサーバーを指す続きのURLにはトークンを送らない()
    {
        _graph.Reply("""{"value":[],"@odata.nextLink":"https://example.com/next"}""");
        await Assert.ThrowsAsync<HttpRequestException>(() => _client.GetDetailsAsync("u", From, From.AddDays(1), default));
        Assert.Single(_graph.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "ErrorAccessDenied")]
    [InlineData(HttpStatusCode.NotFound, "ErrorItemNotFound")]
    public async Task 共有されていなければ空き時間取得に切り替わる(HttpStatusCode status, string code)
    {
        _graph.Reply($$$"""{"error":{"code":"{{{code}}}","message":"denied"}}""", status);
        // 1 件目は日本時間の 12/14 の終日
        _graph.Reply("""
            {"value":[{"scheduleId":"sato@example.com","scheduleItems":[
              {"status":"oof","subject":"休暇","isPrivate":false,"start":{"dateTime":"2026-12-13T15:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"2026-12-14T15:00:00.0000000","timeZone":"UTC"}},
              {"status":"busy","start":{"dateTime":"2026-12-14T01:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"2026-12-14T02:00:00.0000000","timeZone":"UTC"}},
              {"status":"busy","start":{"dateTime":"2026-12-14T01:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"2026-12-14T02:00:00.0000000","timeZone":"UTC"}}]}]}
            """);
        var service = new ScheduleService(_client, "me", new FakeTime(new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero)));

        var result = await service.GetAsync(new TeamMember { UserId = "sato", Mail = "sato@example.com" },
            new(2026, 12, 14), new(2026, 12, 15), false, default);

        Assert.Null(result.Error);
        Assert.True(result.IsLimited);
        Assert.Equal(3, result.Events.Count);
        var holiday = Assert.Single(result.Events, e => e.IsAllDay);
        Assert.Equal(("休暇", new DateTime(2026, 12, 14), new DateTime(2026, 12, 15)), (holiday.Title, holiday.Start, holiday.End));
        Assert.Equal("予定あり", result.Events.First(e => !e.IsAllDay).DisplayTitle);

        Assert.EndsWith("/me/calendar/getSchedule", _graph.Requests[1].Url);
        Assert.Equal("sato@example.com", (string?)_graph.Requests[1].Body!["schedules"]![0]);
        Assert.Equal("2026-12-13T15:00:00", (string?)_graph.Requests[1].Body!["startTime"]!["dateTime"]);
    }

    [Fact]
    public async Task 空き時間も読めない相手は理由を伝える()
    {
        _graph.Reply("""{"value":[{"scheduleId":"x","error":{"message":"not found","responseCode":"ErrorMailRecipientNotFound"}}]}""");
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => _client.GetFreeBusyAsync("x", From, From.AddDays(1), default));
        Assert.Contains("ErrorMailRecipientNotFound", ex.Message);
    }

    [Fact]
    public async Task 要求数の制限とサインイン切れを見分ける()
    {
        _graph.Reply("", HttpStatusCode.TooManyRequests, retryAfter: 7);
        var throttled = await Assert.ThrowsAsync<CalendarThrottledException>(() => _client.GetMeAsync(default));
        Assert.Equal(TimeSpan.FromSeconds(7), throttled.RetryAfter);

        _graph.Reply("", HttpStatusCode.Unauthorized);
        await Assert.ThrowsAsync<CalendarSignInRequiredException>(() => _client.GetMeAsync(default));

        _graph.Reply("<html>proxy</html>", HttpStatusCode.BadGateway);
        Assert.Contains("502", (await Assert.ThrowsAnyAsync<Exception>(() => _client.GetMeAsync(default))).Message);
    }

    [Fact]
    public async Task 変更した項目だけを送る()
    {
        _graph.Reply("{}");
        await _client.UpdateAsync(Event("AAMk/1+2="), new EventChanges { Title = "新" }, default);
        var request = _graph.Requests[0];
        Assert.Equal("PATCH", request.Method);
        Assert.EndsWith("/me/events/AAMk%2F1%2B2%3D", request.Url);
        Assert.Equal(["subject"], request.Body!.AsObject().Select(p => p.Key));
    }

    [Fact]
    public async Task 時間は時刻ありならUTC_終日なら自分のタイムゾーンで送る()
    {
        _graph.Reply("{}");
        await _client.UpdateAsync(Event("e"), new EventChanges { Period = new(false, new(2026, 12, 14, 1, 0, 0), new(2026, 12, 14, 2, 0, 0)) }, default);
        _graph.Reply("{}");
        await _client.UpdateAsync(Event("e"), new EventChanges { Period = new(true, new(2026, 12, 14), new(2026, 12, 15)) }, default);

        var (timed, allDay) = (_graph.Requests[0].Body!, _graph.Requests[1].Body!);
        Assert.Equal(("2026-12-14T01:00:00", "UTC", false), ((string?)timed["start"]!["dateTime"], (string?)timed["start"]!["timeZone"], (bool)timed["isAllDay"]!));
        Assert.Equal(("2026-12-15T00:00:00", "Tokyo Standard Time", true), ((string?)allDay["end"]!["dateTime"], (string?)allDay["end"]!["timeZone"], (bool)allDay["isAllDay"]!));
    }

    [Fact]
    public async Task 参加者の種類を保って送る()
    {
        _graph.Reply("{}");
        await _client.UpdateAsync(Event("e"), new EventChanges
        {
            Attendees = [new("会議室", "room@example.com") { Role = AttendeeRole.Resource }, new("鈴木", "suzuki@example.com")],
        }, default);
        var sent = _graph.Requests[0].Body!["attendees"]!.AsArray();
        Assert.Equal(["resource", "required"], sent.Select(a => (string?)a!["type"]));
        Assert.Equal("room@example.com", (string?)sent[0]!["emailAddress"]!["address"]);
    }

    [Fact]
    public async Task 返信を求めていない会議には返信なしで応答する()
    {
        _graph.Reply("""{"error":{"code":"ErrorInvalidRequest","message":"Your request can't be completed. The meeting organizer hasn't requested a response."}}""", HttpStatusCode.BadRequest);
        _graph.Reply("", HttpStatusCode.Accepted);
        await _client.RespondAsync("e", accept: false, "欠席します", default);
        Assert.All(_graph.Requests, r => Assert.EndsWith("/me/events/e/decline", r.Url));
        Assert.Equal((true, "欠席します"), ((bool)_graph.Requests[0].Body!["sendResponse"]!, (string?)_graph.Requests[0].Body!["comment"]));
        Assert.False((bool)_graph.Requests[1].Body!["sendResponse"]!);
    }

    [Fact]
    public async Task キャンセルと削除を送り分ける()
    {
        _graph.Reply("", HttpStatusCode.Accepted);
        await _client.CancelAsync("e", "中止", default);
        _graph.Reply("", HttpStatusCode.NoContent);
        await _client.DeleteAsync("e", default);
        Assert.Equal(["POST", "DELETE"], _graph.Requests.Select(r => r.Method));
        Assert.EndsWith("/me/events/e/cancel", _graph.Requests[0].Url);
        Assert.Equal("中止", (string?)_graph.Requests[0].Body!["comment"]);
    }

    [Fact]
    public async Task 検索の文字をエスケープし_メールが無ければサインイン名を使う()
    {
        _graph.Reply("""{"value":[{"id":"1","displayName":"佐藤","mail":null,"userPrincipalName":"sato@example.com"}]}""");
        Assert.Equal([new UserInfo("1", "佐藤", "sato@example.com")], await _client.SearchUsersAsync("佐\"藤", default));
        Assert.Contains("\"displayName:佐\\\"藤\" OR \"mail:", Uri.UnescapeDataString(_graph.Requests[0].Url));
        Assert.Contains("eventual", _graph.Requests[0].Headers);
    }

    [Fact]
    public async Task 検索の権限が無ければメールアドレスをそのまま使う()
    {
        var client = new GraphCalendarClient(new HttpClient(_graph), _ => Task.FromResult("token"), Tokyo, canSearch: false);
        Assert.Empty(await client.SearchUsersAsync("佐藤", default));
        Assert.Empty(_graph.Requests);

        ReplyMe("me@example.com");
        Assert.Equal([new UserInfo("sato@example.com", "Sato", "Sato@example.com")], await client.SearchUsersAsync("Sato@example.com", default));
        // 自分は、サインイン名で入力しても自分だと分かる
        ReplyMe("me@example.com");
        Assert.Equal([new UserInfo("id", "自分", "me@example.com")], await client.SearchUsersAsync("UPN@example.com", default));
        Assert.All(_graph.Requests, r => Assert.Contains("/v1.0/me?", r.Url));

        _graph.Reply("""{"value":[]}""");
        await client.GetDetailsAsync("sato@example.com", From, From.AddDays(1), default);
        Assert.Contains("/users/sato%40example.com/calendar/calendarView?", _graph.Requests[^1].Url);
    }

    private static AppSettings Settings(string mail = "me@example.com") => new()
    {
        Provider = "outlook",
        Connections = { ["outlook"] = new() { ["TenantId"] = "contoso.com", ["ClientId"] = Guid.Empty.ToString(), ["Mail"] = mail } },
    };

    private CalendarConnector Connector(AppSettings settings, FakeSignIn signIn) =>
        new([new OutlookCalendarProvider(new HttpClient(_graph), (_, _, scopes) => { _scopes = scopes; return signIn; }, TimeProvider.System)], settings);

    private void ReplyMe(string mail) => _graph.Reply($$"""{"id":"id","displayName":"自分","mail":"{{mail}}","userPrincipalName":"upn@example.com"}""");

    [Theory]
    [InlineData("", true, "User.Read,Calendars.Read,Calendars.Read.Shared")]
    [InlineData("CanSearch", true, "User.Read,User.ReadBasic.All,Calendars.Read,Calendars.Read.Shared")]
    [InlineData("CanEdit", false, "User.Read,Calendars.ReadWrite,Calendars.Read.Shared")]
    [InlineData("CanSearch,CanEdit,CanEditShared", false, "User.Read,User.ReadBasic.All,Calendars.ReadWrite,Calendars.ReadWrite.Shared")]
    public async Task 選んだ機能に要る権限だけを求める(string features, bool isReadOnly, string expected)
    {
        var settings = Settings();
        foreach (var f in features.Split(',', StringSplitOptions.RemoveEmptyEntries)) settings.Connections["outlook"][f] = "true";
        var connector = Connector(settings, new FakeSignIn());
        ReplyMe("me@example.com");
        var c = await connector.ConnectAsync(true, default);

        Assert.Equal((ConnectionState.Connected, isReadOnly), (c.State, c.IsReadOnly));
        Assert.Equal(expected.Split(','), _scopes);
        Assert.Equal(features.Contains("CanSearch") ? UserLookup.NameOrMail : UserLookup.Mail, c.Client.CalendarLookup);
        Assert.Contains(expected.Replace(",", "、") + "\n", connector.ApprovalRequest!.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task 招待の変更だけを選ぶことはできない()
    {
        var settings = Settings();
        settings.Connections["outlook"]["CanEditShared"] = "true";
        Assert.Equal(ConnectionState.NotConfigured, (await Connector(settings, new FakeSignIn()).ConnectAsync(true, default)).State);
    }

    [Fact]
    public async Task 書き込みを許している主催者の予定表から元の予定を探して変える()
    {
        var client = new GraphCalendarClient(new HttpClient(_graph), _ => Task.FromResult("token"), Tokyo, canEditShared: true);
        var invited = Event("mine") with { OrganizerMail = "boss@example.com", SharedId = "u1" };
        _graph.Reply("""{"canEdit":true}""");
        _graph.Reply("""{"value":[{"id":"x","iCalUId":"u0"},{"id":"o/1","iCalUId":"u1"}]}""");
        var original = Assert.Single(await client.FindOriginalsAsync([invited, Event("別") with { OrganizerMail = "BOSS@example.com", SharedId = "u9" }], default));
        Assert.Equal(("mine", new EventOrigin("boss@example.com", "o/1")), (original.Key, original.Value));
        Assert.EndsWith("/users/boss%40example.com/calendar?$select=canEdit", _graph.Requests[0].Url);
        Assert.Contains("/users/boss%40example.com/calendar/calendarView?startDateTime=2026-12-13T01:00:00Z&endDateTime=2026-12-15T02:00:00Z&", _graph.Requests[1].Url);

        _graph.Reply("{}");
        await client.UpdateAsync(invited with { Original = original.Value }, new EventChanges { Location = "会議室" }, default);
        Assert.EndsWith("/users/boss%40example.com/events/o%2F1", _graph.Requests[2].Url);
        Assert.Equal("会議室", (string?)_graph.Requests[2].Body!["location"]!["displayName"]);
    }

    [Theory]
    [InlineData("""{"canEdit":false}""", HttpStatusCode.OK)]
    [InlineData("{}", HttpStatusCode.Forbidden)]
    [InlineData("{}", HttpStatusCode.NotFound)]
    public async Task 書き込めない主催者は一度だけ調べる(string reply, HttpStatusCode status)
    {
        var client = new GraphCalendarClient(new HttpClient(_graph), _ => Task.FromResult("token"), Tokyo, canEditShared: true);
        ScheduleEvent[] invited = [Event("mine") with { OrganizerMail = "boss@example.com", SharedId = "u1" }];
        _graph.Reply(reply, status);
        Assert.Empty(await client.FindOriginalsAsync(invited, default));
        Assert.Empty(await client.FindOriginalsAsync(invited, default));
        Assert.Single(_graph.Requests);

        // 権限を選んでいなければ、調べもしない
        Assert.Empty(await _client.FindOriginalsAsync(invited, default));
        Assert.Single(_graph.Requests);
    }

    [Fact]
    public async Task 追加は要求の番号を付けて全項目を送る()
    {
        _graph.Reply("{}", HttpStatusCode.Created);
        await _client.CreateAsync(new("打ち合わせ", "議題", false, new(2026, 12, 14, 1, 0, 0), new(2026, 12, 14, 2, 0, 0), [new("鈴木", "suzuki@example.com")]) { Location = "会議室" }, "r1", default);
        var request = _graph.Requests[0];
        Assert.Equal(("POST", "https://graph.microsoft.com/v1.0/me/events"), (request.Method, request.Url));
        Assert.Equal(["attendees", "body", "end", "isAllDay", "location", "start", "subject", "transactionId"], request.Body!.AsObject().Select(p => p.Key).Order());
        Assert.Equal(("r1", "2026-12-14T01:00:00"), ((string?)request.Body["transactionId"], (string?)request.Body["start"]!["dateTime"]));
    }

    [Fact]
    public async Task 読み取り専用なら自分の予定も変更させない()
    {
        _graph.Reply($$"""{"value":[{{Meeting}},{{Meeting.Replace("\"isOrganizer\":false", "\"isOrganizer\":true").Replace("AAMk", "own")}}]}""");
        var service = new ScheduleService(_client, "me", new FakeTime(new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero)), isReadOnly: true);
        var events = (await service.GetAsync(new TeamMember { UserId = "me" }, new(2026, 12, 14), new(2026, 12, 15), false, default)).Events;

        Assert.Equal([EventKind.Invited, EventKind.Organized], events.Select(e => e.Kind).Order(Comparer<EventKind>.Create((a, b) => b.CompareTo(a))));
        Assert.All(events, e => Assert.False(e.CanEdit || e.CanRespond || e.CanDelete));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteAsync(events[0], null, default));
        Assert.Single(_graph.Requests);
    }

    [Theory]
    [InlineData("consent_required", "AADSTS90094: The grant requires admin permission.", "（AADSTS90094）。管理者の承認が必要です")]
    [InlineData("access_denied", "Unknown error", "（access_denied）。アクセス許可への同意が得られていません")]
    [InlineData("server_error", "AADSTS99999: ???", "（AADSTS99999）。\n\nAADSTS99999: ???")]
    public void サインインのエラーは番号と次にすることを示す(string error, string message, string expected) =>
        Assert.Contains(expected, SignInError.Describe(new Microsoft.Identity.Client.MsalServiceException(error, message)));

    [Fact]
    public void 管理者への依頼文に承認用のURLを入れる()
    {
        var text = Connector(Settings(), new FakeSignIn()).ApprovalRequest!;
        Assert.Contains("https://login.microsoftonline.com/contoso.com/v2.0/adminconsent?client_id=" + Guid.Empty, text);
        Assert.Contains("scope=https%3A%2F%2Fgraph.microsoft.com%2FUser.Read%20", text);
        Assert.Contains("offline_access&redirect_uri=http%3A%2F%2Flocalhost", text);
        Assert.DoesNotContain("me@example.com", text);
        Assert.Null(Connector(Settings(mail: ""), new FakeSignIn()).ApprovalRequest);
    }

    [Fact]
    public async Task 設定が足りなければ接続しに行かない()
    {
        var settings = Settings();
        settings.Connections["outlook"].Remove("ClientId");
        var c = await Connector(settings, new FakeSignIn()).ConnectAsync(true, default);
        Assert.Equal(ConnectionState.NotConfigured, c.State);
        Assert.Empty(_graph.Requests);
    }

    [Fact]
    public async Task 前回のサインインを引き継ぎ_無ければ操作を求める()
    {
        var signIn = new FakeSignIn();
        var connector = Connector(Settings("ME@example.com"), signIn);
        Assert.Equal(ConnectionState.SignInRequired, (await connector.ConnectAsync(false, default)).State);
        Assert.Equal(0, signIn.Interactive);

        ReplyMe("me@example.com");
        var connected = await connector.ConnectAsync(true, default);
        Assert.Equal((ConnectionState.Connected, "id"), (connected.State, connected.Me.UserId));
        Assert.Equal(1, signIn.Interactive);

        ReplyMe("me@example.com");
        Assert.Equal(ConnectionState.Connected, (await connector.ConnectAsync(true, default)).State);
        Assert.Equal(1, signIn.Interactive);
    }

    [Fact]
    public async Task 設定と違うアカウントでは接続しない()
    {
        var signIn = new FakeSignIn { IsSignedIn = true };
        var connector = Connector(Settings(), signIn);
        ReplyMe("other@example.com");
        var c = await connector.ConnectAsync(false, default);
        Assert.Equal(ConnectionState.SignInRequired, c.State);
        Assert.Contains("other@example.com", c.Problem);
        await Assert.ThrowsAsync<CalendarSignInRequiredException>(() => c.Client.SearchUsersAsync("a", default));

        // 操作できるときは、サインインし直させる
        ReplyMe("other@example.com");
        ReplyMe("me@example.com");
        Assert.Equal(ConnectionState.Connected, (await connector.ConnectAsync(true, default)).State);
        Assert.Equal(1, signIn.Interactive);
    }

    [Fact]
    public async Task 接続できなければ理由を返す()
    {
        var c = await Connector(Settings(), new FakeSignIn { IsSignedIn = true }).ConnectAsync(false, default);
        Assert.Equal(ConnectionState.Failed, c.State);
        Assert.Contains("サーバーに接続できませんでした", c.Problem);
    }

    [Fact]
    public void 以前の設定ファイルのチームは見本のものとして読む()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{"TenantId":null,"ClientId":null,"Teams":[{"Name":"a"}]}""");
            var settings = new SettingsStore(path).Load(out var warning);
            Assert.Null(warning);
            Assert.Equal(("sample", "sample"), (settings.Provider, settings.Teams[0].Provider));

            var saved = Settings();
            new SettingsStore(path).Save(saved);
            Assert.Equal("contoso.com", new SettingsStore(path).Load(out _).ConnectionOf("outlook")["TenantId"]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("", "User.Read Calendars.Read Calendars.Read.Shared")]
    [InlineData("true", "User.Read Calendars.ReadWrite Calendars.Read.Shared")]
    public async Task 個人のアカウントでは_自分の一覧の予定表を並べる(string canEdit, string scopes)
    {
        const string Me = """{"id":"me","displayName":"試験 花子","mail":null,"userPrincipalName":"me@example.com"}""";
        const string Calendars = """{"value":[{"id":"c1","name":"予定表","isDefaultCalendar":true},{"id":"c/2=","name":"家族の予定表","isDefaultCalendar":false}]}""";
        const string Events = """{"value":[]}""";
        var settings = new AppSettings
        {
            Provider = "outlook-personal",
            Connections = { ["outlook-personal"] = new() { ["ClientId"] = Guid.Empty.ToString(), ["CanEdit"] = canEdit } },
        };
        var signIn = new FakeSignIn();
        var connector = new CalendarConnector([new PersonalOutlookProvider(new HttpClient(_graph), (_, s) => { _scopes = s; return signIn; }, TimeProvider.System)], settings);
        Assert.Equal(ConnectionState.SignInRequired, (await connector.ConnectAsync(false, default)).State);

        _graph.Reply(Me);
        var c = await connector.ConnectAsync(true, default);
        Assert.Equal((ConnectionState.Connected, canEdit == "", new UserInfo("me", "試験 花子", "me@example.com")), (c.State, c.IsReadOnly, c.Me));
        Assert.Equal(scopes, string.Join(" ", _scopes));
        Assert.Null(connector.ApprovalRequest);
        Assert.Equal((UserLookup.CalendarName, UserLookup.Mail), (c.Client.CalendarLookup, c.Client.UserLookup));

        _graph.Reply(Me);
        _graph.Reply(Calendars);
        Assert.Equal([c.Me, new UserInfo("c/2=", "家族の予定表", "")], await c.Client.SearchCalendarsAsync("予定表", default));

        _graph.Reply(Events);
        await c.Client.GetDetailsAsync("me", From, From.AddDays(1), default);
        Assert.Contains("/v1.0/me/calendar/calendarView?", _graph.Requests[^1].Url);
        _graph.Reply(Events);
        await c.Client.GetDetailsAsync("c/2=", From, From.AddDays(1), default);
        Assert.Contains("/v1.0/me/calendars/c%2F2%3D/calendarView?", _graph.Requests[^1].Url);

        // 空き時間取得は使えないので、切り替えずに失敗を伝える
        _graph.Reply("""{"error":{"code":"ErrorItemNotFound","message":"x"}}""", HttpStatusCode.NotFound);
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => c.Client.GetDetailsAsync("c/2=", From, From.AddDays(1), default));
        Assert.IsNotType<CalendarAccessDeniedException>(ex);
    }

    private sealed class FakeSignIn : IGraphSignIn
    {
        public bool IsSignedIn { get; set; }
        public int Interactive { get; private set; }

        public Task<bool> TrySilentAsync(string mail, CancellationToken ct) => Task.FromResult(IsSignedIn);
        public Task<string> GetTokenAsync(CancellationToken ct) => Task.FromResult("token");
        public Task SignOutAsync() => Task.CompletedTask;

        public Task SignInAsync(CancellationToken ct)
        {
            Interactive++;
            IsSignedIn = true;
            return Task.CompletedTask;
        }
    }
}
