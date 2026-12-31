using TeamScheduleChart.Stub;

namespace TeamScheduleChart.Core.Tests;

public class StubTests
{
    private static readonly DateOnly Mon = new(2026, 12, 14);

    private static async Task<(ScheduleService Service, Func<string, Task<IReadOnlyList<ScheduleEvent>>> Read)> CreateAsync()
    {
        var time = new FakeTime(new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero));
        var client = new StubCalendarClient(time) { Latency = TimeSpan.Zero };
        var service = new ScheduleService(client, StubCalendarClient.Me.UserId, time);
        var users = await client.SearchUsersAsync("@", default);
        return (service, async id => (await service.GetAsync(
            TeamMember.From(users.Single(u => u.UserId == id)), Mon, Mon.AddDays(14), false, default)).Events);
    }

    [Fact]
    public async Task 会議の変更とキャンセルが参加者の予定表にも出る()
    {
        var (service, read) = await CreateAsync();
        var weekly = (await read("stub-me")).First(e => e.Title == "週次定例");
        Assert.Equal(EventKind.Organized, weekly.Kind);
        await read("stub-sato");

        await service.UpdateAsync(weekly, new EventChanges
        {
            Title = "臨時の定例",
            Period = new(false, new(2026, 12, 15, 20, 0, 0), new(2026, 12, 15, 21, 0, 0)),
            Attendees = [new("佐藤", "sato@example.com"), new("小林", "kobayashi@example.com")],
        }, default);

        var moved = (await read("stub-me")).Single(e => e.Title == "臨時の定例");
        Assert.Equal(new DateTime(2026, 12, 15, 20, 0, 0), moved.Start);
        Assert.Contains(await read("stub-sato"), e => e.Title == "臨時の定例");
        Assert.Contains(await read("stub-kobayashi"), e => e.Title == "臨時の定例");
        Assert.Single(await read("stub-suzuki"), e => e.Title == "週次定例");

        await service.DeleteAsync(moved, null, default);
        Assert.DoesNotContain(await read("stub-me"), e => e.Title == "臨時の定例");
        Assert.DoesNotContain(await read("stub-sato"), e => e.Title == "臨時の定例");
    }

    [Fact]
    public async Task 招待に応答できる()
    {
        var (service, read) = await CreateAsync();
        var invites = (await read("stub-me")).Where(e => e.Title == "採用面接").ToList();
        Assert.All(invites, e => Assert.Equal((EventKind.Invited, ResponseStatus.NotResponded), (e.Kind, e.Response)));

        await service.RespondAsync(invites[0], true, null, default);
        await service.RespondAsync(invites[1], false, null, default);

        var left = Assert.Single(await read("stub-me"), e => e.Title == "採用面接");
        Assert.Equal((invites[0].Id, ResponseStatus.Accepted), (left.Id, left.Response));
    }

    [Fact]
    public async Task 追加した予定が招待した人にも出て_送り直しても増えない()
    {
        var (service, read) = await CreateAsync();
        var draft = new EventDraft("新しい会議", "", false, new(2026, 12, 15, 19, 0, 0), new(2026, 12, 15, 20, 0, 0), [new("佐藤", "sato@example.com")]) { Location = "会議室 B" };
        await service.CreateAsync(draft, "r", default);
        await service.CreateAsync(draft, "r", default);

        var mine = Assert.Single(await read("stub-me"), e => e.Title == "新しい会議");
        Assert.Equal((EventKind.Organized, new DateTime(2026, 12, 15, 19, 0, 0), "会議室 B"), (mine.Kind, mine.Start, mine.Location));
        Assert.Single(await read("stub-sato"), e => e.Title == "新しい会議");
        Assert.DoesNotContain(await read("stub-suzuki"), e => e.Title == "新しい会議");
        await service.DeleteAsync(mine, null, default);
        Assert.DoesNotContain(await read("stub-sato"), e => e.Title == "新しい会議");
    }

    [Fact]
    public async Task 書き込みを許している主催者の会議は招待された側から変えられる()
    {
        var (service, read) = await CreateAsync();
        var review = (await read("stub-me")).First(e => e.Title == "設計レビュー");
        Assert.Equal((EventKind.Invited, true), (review.Kind, review.CanEdit));
        Assert.All((await read("stub-me")).Where(e => e.Title == "採用面接"), e => Assert.False(e.CanEdit));

        await service.UpdateAsync(review, new EventChanges { Title = "変えた会議" }, default);
        foreach (var id in new[] { "stub-me", "stub-sato", "stub-suzuki" }) Assert.Single(await read(id), e => e.Title == "変えた会議");
    }

    [Fact]
    public async Task 見本のチームで取得の各経路を通せる()
    {
        var time = new FakeTime(new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero));
        var service = new ScheduleService(
            new StubCalendarClient(time) { Latency = TimeSpan.Zero }, StubCalendarClient.Me.UserId, time);
        var results = new Dictionary<string, MemberSchedule>();
        foreach (var m in StubCalendarClient.CreateSampleTeams().SelectMany(t => t.Members))
        {
            results[m.UserId] = await service.GetAsync(m, new(2026, 12, 14), new(2026, 12, 28), false, default);
        }

        Assert.Contains(results["stub-me"].Events, e => e.Title == "週次定例" && e.Start == new DateTime(2026, 12, 14, 10, 0, 0));
        Assert.All(results["stub-takahashi"].Events, e => Assert.NotNull(e.Title));
        Assert.All(results["stub-tanaka"].Events, e => Assert.Equal("予定あり", e.DisplayTitle));
        Assert.NotNull(results["stub-ito"].Error);
        Assert.Null(results["stub-watanabe"].Error);
        Assert.Contains(results["stub-sato"].Events, e => e.DisplayTitle == "非公開の予定");
    }
}
