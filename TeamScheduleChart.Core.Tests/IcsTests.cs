using System.Net;
using TeamScheduleChart.Ics;

namespace TeamScheduleChart.Core.Tests;

public class IcsTests
{
    private const string Url = "https://example.com/a.ics";
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time");

    private readonly FakeServer _server = new();
    private readonly IcsCalendarClient _client;

    public IcsTests() => _client = new IcsCalendarClient(new HttpClient(_server), Url, Tokyo);

    private static string Calendar(params string[] lines) =>
        string.Join("\r\n", ["BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//test//", .. lines, "END:VCALENDAR", ""]);

    private static string[] Event(params string[] lines) => ["BEGIN:VEVENT", "UID:u1", "DTSTAMP:20260101T000000Z", .. lines, "END:VEVENT"];

    /// <summary>日本時間の from から to までの予定。</summary>
    private static IReadOnlyList<ScheduleEvent> Read(string text, DateTime from, DateTime to) =>
        CalendarFile.Parse(text, Tokyo).GetEvents(from.AddHours(-9), to.AddHours(-9), default);

    private static DateTime Day(int day, int hour = 0, int month = 12) => new(2026, month, day, hour, 0, 0);

    [Fact]
    public void 項目を写す()
    {
        var e = Assert.Single(Read(Calendar(Event(
            "SUMMARY:定例\\, 週次", "DESCRIPTION:1 行目\\n2 行", " 目", "LOCATION:会議室 A", "CLASS:PRIVATE",
            "ORGANIZER;CN=佐藤:mailto:sato@example.com", "ATTENDEE;CN=佐藤:mailto:sato@example.com",
            "ATTENDEE;ROLE=OPT-PARTICIPANT:mailto:suzuki@example.com", "ATTENDEE;CUTYPE=ROOM;CN=会議室 A:mailto:room@example.com",
            "DTSTART:20261214T010000Z", "DTEND:20261214T020000Z")), Day(14), Day(15)));

        Assert.Equal((Day(14, 1), Day(14, 2)), (e.Start, e.End));
        Assert.Equal(("定例, 週次", "1 行目\n2 行目", "会議室 A", "佐藤", "sato@example.com"), (e.Title, e.Body, e.Location, e.Organizer, e.OrganizerMail));
        Assert.Equal([(AttendeeRole.Optional, "suzuki@example.com"), (AttendeeRole.Resource, "会議室 A")], e.Attendees.Select(a => (a.Role, a.Name)));
        Assert.True(e is { IsPrivate: true, IsRecurring: false, IsAllDay: false, Status: BusyStatus.Busy });
    }

    [Theory]
    [InlineData("DTSTART:20261214T100000", null)] // タイムゾーンなし
    [InlineData("DTSTART;TZID=Asia/Tokyo:20261214T100000", null)]
    [InlineData("DTSTART;TZID=Tokyo Standard Time:20261214T100000", null)]
    [InlineData("DTSTART;TZID=\"(UTC+09:00) 大阪、札幌、東京\":20261214T100000", "TZID:(UTC+09:00) 大阪、札幌、東京|+0900")]
    [InlineData("DTSTART;TZID=\"(UTC+05:30) チェンナイ\":20261214T063000", "TZID:(UTC+05:30) チェンナイ|+0530")]
    [InlineData("DTSTART;TZID=Custom:20261213T200000", "TZID:Custom|-0500")]
    [InlineData("DTSTART;TZID=Unknown:20261214T100000", null)]
    public void どのタイムゾーンの書き方でも同じ時刻になる(string start, string? zone)
    {
        string[] block = zone?.Split('|') is [var id, var offset]
            ? ["BEGIN:VTIMEZONE", id, "BEGIN:STANDARD", "DTSTART:16010101T000000", "TZOFFSETFROM:" + offset, "TZOFFSETTO:" + offset, "END:STANDARD", "END:VTIMEZONE"]
            : [];
        var e = Assert.Single(Read(Calendar([.. block, .. Event(start, "DURATION:PT1H30M")]), Day(14), Day(15)));
        Assert.Equal((Day(14, 1), Day(14, 2).AddMinutes(30)), (e.Start, e.End));
    }

    [Fact]
    public void 終日の予定は日付のまま扱い_終了が無ければ1日とする()
    {
        var text = Calendar(Event("SUMMARY:休み", "DTSTART;VALUE=DATE:20261214", "TRANSP:TRANSPARENT"));
        var e = Assert.Single(Read(text, Day(14), Day(15)));
        Assert.Equal((true, Day(14), Day(15), BusyStatus.Free), (e.IsAllDay, e.Start, e.End, e.Status));
        Assert.Empty(Read(text, Day(13), Day(14)));
        Assert.Empty(Read(text, Day(15), Day(16)));
    }

    [Fact]
    public void 期間の前から続く予定も含める()
    {
        Assert.Single(Read(Calendar(Event("DTSTART;VALUE=DATE:20261201", "DTEND;VALUE=DATE:20261225")), Day(14), Day(15)));
        Assert.Single(Read(Calendar(Event("DTSTART:20261201T000000Z", "DTEND:20261225T000000Z")), Day(14), Day(15)));
        // 前の回から続く、繰り返しの予定
        Assert.Single(Read(Calendar(Event("DTSTART;VALUE=DATE:20261101", "DTEND;VALUE=DATE:20261121", "RRULE:FREQ=MONTHLY")), Day(14), Day(15)));
    }

    [Fact]
    public void 繰り返しは1回ごとに分け_除いた回と変えた回を反映する()
    {
        var text = Calendar([
            .. Event("SUMMARY:朝会", "DTSTART;TZID=Asia/Tokyo:20200106T100000", "DTEND;TZID=Asia/Tokyo:20200106T110000",
                "RRULE:FREQ=WEEKLY;BYDAY=MO,WE,FR", "EXDATE;TZID=Asia/Tokyo:20261216T100000"),
            .. Event("SUMMARY:朝会（変更）", "RECURRENCE-ID;TZID=Asia/Tokyo:20261218T100000", "DTSTART;TZID=Asia/Tokyo:20261219T130000", "DTEND;TZID=Asia/Tokyo:20261219T140000")]);

        var events = Read(text, Day(14), Day(21));

        Assert.Equal([("朝会", Day(14, 1)), ("朝会（変更）", Day(19, 4))], events.Select(e => (e.Title, e.Start)));
        Assert.All(events, e => Assert.True(e.IsRecurring));
        Assert.Equal(2, events.Select(e => e.Id).Distinct().Count());
    }

    [Fact]
    public void 夏時間のある地域の繰り返しは_現地の時刻を保つ()
    {
        var text = Calendar(Event("DTSTART;TZID=Eastern Standard Time:20260601T090000", "DURATION:PT1H", "RRULE:FREQ=DAILY"));
        Assert.Equal(Day(8, 13, 7), Read(text, Day(8, 12, 7), Day(9, 12, 7)).Single().Start);
        Assert.Equal(Day(8, 14), Read(text, Day(8, 12), Day(9, 12)).Single().Start);
    }

    [Fact]
    public async Task 当てはまる日の無い繰り返しでも終わる()
    {
        var text = Calendar(Event("DTSTART:20260101T000000Z", "RRULE:FREQ=DAILY;BYMONTH=2;BYMONTHDAY=30"));
        await Task.Run(() =>
        {
            try { Read(text, Day(14), Day(15)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
        }).WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Theory]
    [InlineData("STATUS:TENTATIVE", BusyStatus.Tentative)]
    [InlineData("X-MICROSOFT-CDO-BUSYSTATUS:OOF", BusyStatus.OutOfOffice)]
    [InlineData("X-MICROSOFT-CDO-BUSYSTATUS:WORKINGELSEWHERE", BusyStatus.WorkingElsewhere)]
    [InlineData("STATUS:CONFIRMED", BusyStatus.Busy)]
    public void 予定の状態を決める(string line, BusyStatus expected) =>
        Assert.Equal(expected, Read(Calendar(Event("DTSTART:20261214T010000Z", line)), Day(14), Day(15)).Single().Status);

    [Fact]
    public void 中止された予定は出さない() =>
        Assert.Empty(Read(Calendar(Event("DTSTART:20261214T010000Z", "STATUS:CANCELLED")), Day(14), Day(15)));

    [Fact]
    public async Task URLを入力すると予定表の名前で追加でき_webcalも使える()
    {
        _server.Reply(Calendar("X-WR-CALNAME:祝日"));
        Assert.Equal([new UserInfo(Url, "祝日", "")], await _client.SearchCalendarsAsync(" webcal://example.com/a.ics ", default));
        Assert.Equal(Url, _server.Requests[0].Url);
        _server.Reply(Calendar());
        Assert.Equal("example.com", (await _client.SearchCalendarsAsync("https://example.com/b.ics", default)).Single().DisplayName);
        Assert.Empty(await _client.SearchCalendarsAsync("祝日", default));
        Assert.Empty(await _client.SearchCalendarsAsync("file:///c:/a.ics", default));
        Assert.Equal(2, _server.Requests.Count);
    }

    [Fact]
    public async Task 変わっていなければ前に読んだものを使う()
    {
        _server.Reply(Calendar(Event("DTSTART:20261214T010000Z")), tag: "\"v1\"");
        Assert.Single(await _client.GetDetailsAsync(Url, Day(14), Day(15), default));
        _server.Reply("", HttpStatusCode.NotModified);
        Assert.Single(await _client.GetDetailsAsync(Url, Day(14), Day(15), default));
        Assert.Contains("\"v1\"", _server.Requests[1].Headers);
    }

    [Fact]
    public async Task 読めないときは次にすることを伝える()
    {
        _server.Reply("", HttpStatusCode.NotFound);
        Assert.Contains("URL が正しいか", (await Assert.ThrowsAsync<HttpRequestException>(() => _client.GetMeAsync(default))).Message);
        _server.Reply("<html>ログイン</html>");
        Assert.Contains("ICS", (await Assert.ThrowsAsync<FormatException>(() => _client.GetMeAsync(default))).Message);
    }

    [Fact]
    public async Task 接続は見るだけになる()
    {
        var settings = new AppSettings { Provider = "icalendar", Connections = { ["icalendar"] = new() { ["Url"] = "example.com" } } };
        var connector = new CalendarConnector([new IcsCalendarProvider(new HttpClient(_server), Tokyo)], settings);
        Assert.Equal(ConnectionState.NotConfigured, (await connector.ConnectAsync(true, default)).State);
        settings.Connections["icalendar"]["Url"] = "webcal://example.com/a.ics";
        _server.Reply(Calendar("X-WR-CALNAME:自分"));
        var c = await connector.ConnectAsync(false, default);
        Assert.Equal((ConnectionState.Connected, true, new UserInfo(Url, "自分", ""), "自分"), (c.State, c.IsReadOnly, c.Me, c.Me.Label));
    }
}
