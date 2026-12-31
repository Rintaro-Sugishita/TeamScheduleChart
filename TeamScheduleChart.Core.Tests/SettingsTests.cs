namespace TeamScheduleChart.Core.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tsc-test").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private WorkCalendar Load(string? path, WorkSettings? own = null) =>
        new WorkManageCalendarProvider(path).Load(own ?? new WorkSettings());

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"Z:\存在しない場所")]
    public void WorkManageが無ければ自分の設定を使う(string? path)
    {
        var c = Load(path);
        Assert.False(c.HolidaysFromWorkManage);
        Assert.False(c.HoursFromWorkManage);
        Assert.Null(c.Warning);
        Assert.True(c.IsNonWorkingDay(new(2026, 12, 19)));
        Assert.False(c.IsNonWorkingDay(new(2026, 12, 18)));
        Assert.Equal((9, 18), (c.FirstHour, c.EndHour));
    }

    [Fact]
    public void WorkManageの休日と始業終業を読む()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "holidays"));
        File.WriteAllText(Path.Combine(_dir, "holidays", "custom-2026-12.txt"),
            "2026/12/18\r\nメモ\r\n\r\n2026/12/20\r\n", new System.Text.UTF8Encoding(true));
        File.WriteAllText(Path.Combine(_dir, "time.json"),
            """{"StartTime":"08:30:00","RegularTime":"17:15:00","BreakTimes":{"Items":[{"StartTime":"12:00:00","EndTime":"12:45:00","Span":"00:45:00"},{"StartTime":"15:00:00","EndTime":"15:00:00"}]}}""");

        var c = Load(_dir + "\r\n");

        Assert.True(c.HolidaysFromWorkManage);
        Assert.True(c.HoursFromWorkManage);
        Assert.True(c.IsNonWorkingDay(new(2026, 12, 18)));
        Assert.False(c.IsNonWorkingDay(new(2026, 12, 19)));
        Assert.Equal((8, 18), (c.FirstHour, c.EndHour));
        Assert.Equal([new BreakTime(new(12, 0), new(12, 45))], c.Breaks);
        // 登録の無い月は曜日で決める
        Assert.True(c.IsNonWorkingDay(new(2027, 1, 2)));
        Assert.False(c.IsNonWorkingDay(new(2027, 1, 4)));
    }

    [Theory]
    [InlineData("""{"StartTime":"00:00:00","RegularTime":"00:00:00"}""", false)]
    [InlineData("{壊れた", true)]
    public void 始業終業が使えなければ自分の設定で補う(string json, bool warns)
    {
        File.WriteAllText(Path.Combine(_dir, "time.json"), json);
        var c = Load(_dir, new WorkSettings { WorkStart = new(10, 0), WorkEnd = new(19, 0) });
        Assert.False(c.HoursFromWorkManage);
        Assert.Equal((10, 19), (c.FirstHour, c.EndHour));
        Assert.Equal([new BreakTime(new(12, 0), new(13, 0))], c.Breaks);
        Assert.Equal(warns, c.Warning is not null);
    }

    [Fact]
    public void WorkManageに休憩が無ければ休憩なしとする()
    {
        File.WriteAllText(Path.Combine(_dir, "time.json"), """{"StartTime":"09:00:00","RegularTime":"18:00:00"}""");
        Assert.Empty(Load(_dir).Breaks);
    }

    [Fact]
    public void 設定を保存して読み戻せる()
    {
        var store = new SettingsStore(Path.Combine(_dir, "sub", "settings.json"));
        var s = new AppSettings { LastViewMode = ViewMode.Day };
        s.Work.NonWorkingWeekdays = [DayOfWeek.Wednesday];
        s.Work.Breaks = [new(new(11, 30), new(12, 15))];
        s.Teams.Add(new Team { Name = "開発", Members = [new() { UserId = "b" }, new() { UserId = "a" }] });
        store.Save(s);
        store.Save(s);

        var loaded = store.Load(out var warning);

        Assert.Null(warning);
        Assert.Equal(ViewMode.Day, loaded.LastViewMode);
        Assert.Equal([DayOfWeek.Wednesday], loaded.Work.NonWorkingWeekdays);
        Assert.Equal([new BreakTime(new(11, 30), new(12, 15))], loaded.Work.Breaks);
        Assert.Equal(["b", "a"], loaded.Teams.Single().Members.Select(m => m.UserId));
    }

    [Fact]
    public void 壊れた設定は退避して初期設定で始める()
    {
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, "{壊れた");
        var loaded = new SettingsStore(path).Load(out var warning);
        Assert.NotNull(warning);
        Assert.Empty(loaded.Teams);
        Assert.Equal("{壊れた", File.ReadAllText(path + ".broken"));
    }
}
