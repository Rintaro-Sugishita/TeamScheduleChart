namespace TeamScheduleChart.Core;

public enum ViewMode
{
    Day,
    Week,

    /// <summary>1 人の 1 か月。1 行を 1 日とする。</summary>
    Month,
}

public enum AppTheme
{
    /// <summary>Windows の設定に合わせる。</summary>
    System,
    Light,
    Dark,
}

/// <summary>settings.json の内容。</summary>
public sealed class AppSettings
{
    /// <summary>使う予定表の種類（<see cref="ICalendarProvider.Id"/>）。</summary>
    public string Provider { get; set; } = Team.SampleProvider;

    /// <summary>種類ごとの接続の設定。種類を切り替えて戻しても入力し直さずに済むよう、全種類の分を残す。</summary>
    public Dictionary<string, Dictionary<string, string>> Connections { get; set; } = [];

    public List<Team> Teams { get; set; } = [];
    public WorkSettings Work { get; set; } = new();
    public bool HideNonWorkingTimes { get; set; } = true;
    public AppTheme Theme { get; set; }
    public Guid? LastTeamId { get; set; }
    public ViewMode LastViewMode { get; set; } = ViewMode.Week;

    public IReadOnlyDictionary<string, string> ConnectionOf(string provider) =>
        Connections.GetValueOrDefault(provider) ?? [];
}

public sealed class Team
{
    public const string SampleProvider = "sample";

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>メンバーが載っている予定表の種類。書いていない設定ファイルは、見本しか無かったころのもの。</summary>
    public string Provider { get; set; } = SampleProvider;

    public int Order { get; set; }
    public List<TeamMember> Members { get; set; } = [];
}

public sealed class TeamMember
{
    public string UserId { get; set; } = "";
    public string Mail { get; set; } = "";

    /// <summary>利用者が付けた表示名。空なら <see cref="DirectoryName"/> を使う。</summary>
    public string DisplayName { get; set; } = "";

    /// <summary>追加したときの Entra の表示名。</summary>
    public string DirectoryName { get; set; } = "";

    public int Order { get; set; }

    public string Label =>
        !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName
        : !string.IsNullOrWhiteSpace(DirectoryName) ? DirectoryName
        : Mail;

    public static TeamMember From(UserInfo user) =>
        new() { UserId = user.UserId, Mail = user.Mail, DirectoryName = user.DisplayName };
}

/// <summary>WorkManage のデータが無いときに使う稼働日と稼働時間。</summary>
public sealed class WorkSettings
{
    public List<DayOfWeek> NonWorkingWeekdays { get; set; } = [DayOfWeek.Saturday, DayOfWeek.Sunday];
    public TimeOnly WorkStart { get; set; } = new(9, 0);
    public TimeOnly WorkEnd { get; set; } = new(18, 0);
    public List<BreakTime> Breaks { get; set; } = [new(new(12, 0), new(13, 0))];
}

/// <summary>1 日の中の休憩。</summary>
public sealed record BreakTime(TimeOnly Start, TimeOnly End);
