using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TeamScheduleChart.Core;

namespace TeamScheduleChart.ViewModels;

/// <summary>設定画面。保存するまで元の設定には触れない。</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly CalendarConnection _connection;

    public SettingsViewModel(AppSettings settings, WorkCalendar calendar, CalendarConnection connection,
        IReadOnlyList<ICalendarProvider> providers)
    {
        _connection = connection;
        Providers = [.. providers.Select(p => new ProviderEditor(p, settings.ConnectionOf(p.Id)))];
        SelectedProvider = Providers.First(p => p.Id == connection.Provider.Id);
        SignInText = connection.State == ConnectionState.Connected
            ? $"{connection.Provider.Name} に {connection.Me.Label} として接続中"
            : "接続していません";
        CanSignOut = connection.State == ConnectionState.Connected && connection.Provider.HasSignIn;

        Search = new UserSearch(connection.Client, forCalendars: true, AddMember);
        foreach (var team in settings.Teams.Where(t => t.Provider == connection.Provider.Id)) Teams.Add(new TeamEditor(team));
        SelectedTeam = Teams.FirstOrDefault(t => t.Id == settings.LastTeamId) ?? Teams.FirstOrDefault();

        DayOfWeek[] order = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
            DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];
        Weekdays = [.. order.Select(d => new WeekdayOption(d, settings.Work.NonWorkingWeekdays.Contains(d)))];
        WorkStart = settings.Work.WorkStart.ToTimeSpan();
        WorkEnd = settings.Work.WorkEnd.ToTimeSpan();
        Theme = settings.Theme;
        Breaks = FormatBreaks(settings.Work.Breaks);

        HolidaySource = calendar.HolidaysFromWorkManage
            ? "WorkManage の休日を使用中。下の曜日は、休日の登録が 1 件もない月にだけ使います。"
            : "下の曜日を使用中。WorkManage の休日は見つかりませんでした。";
        HoursSource = calendar.HoursFromWorkManage
            ? $"WorkManage の設定（{calendar.Start:H\\:mm} – {calendar.End:H\\:mm}、休憩 {(calendar.Breaks.Count == 0 ? "なし" : FormatBreaks(calendar.Breaks))}）を使用中。下の時刻は使いません。"
            : "下の時刻を使用中。WorkManage の始業・終業は見つかりませんでした。";
    }

    public IReadOnlyList<ProviderEditor> Providers { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TeamNotice))]
    public partial ProviderEditor SelectedProvider { get; set; }

    [ObservableProperty] public partial string SignInText { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SignOutCommand))]
    public partial bool CanSignOut { get; set; }

    public bool IsSignedOut { get; private set; }

    /// <summary>接続に関わる設定を変えたか。</summary>
    public bool IsConnectionChanged => SelectedProvider.Id != _connection.Provider.Id || SelectedProvider.IsChanged;

    public bool NeedsReconnect => IsConnectionChanged || IsSignedOut;

    /// <summary>チームは予定表の種類ごとに持つので、どの種類のチームを編集しているかを示す。</summary>
    public string? TeamNotice => SelectedProvider.Id == _connection.Provider.Id ? null
        : $"ここに出ているのは「{_connection.Provider.Name}」のチームです。「{SelectedProvider.Name}」のチームは、保存して接続してから登録します。";

    public ObservableCollection<TeamEditor> Teams { get; } = [];
    public UserSearch Search { get; }
    public IReadOnlyList<WeekdayOption> Weekdays { get; }
    public string HolidaySource { get; }
    public string HoursSource { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTeam))]
    [NotifyCanExecuteChangedFor(nameof(RemoveTeamCommand), nameof(MoveTeamUpCommand), nameof(MoveTeamDownCommand))]
    public partial TeamEditor? SelectedTeam { get; set; }

    [ObservableProperty] public partial TimeSpan? WorkStart { get; set; }
    [ObservableProperty] public partial TimeSpan? WorkEnd { get; set; }

    /// <summary>休憩。「12:00-13:00, 15:00-15:15」の形。空なら休憩なし。</summary>
    [ObservableProperty] public partial string Breaks { get; set; }
    [ObservableProperty] public partial AppTheme Theme { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }

    public bool HasTeam => SelectedTeam is not null;

    /// <summary>入力を確かめる。問題があれば Error に入れて false を返す。</summary>
    public bool Validate()
    {
        Error = Teams.Any(t => string.IsNullOrWhiteSpace(t.Name)) ? "チーム名を入力してください。"
            : ToTime(WorkStart) is not { } start || ToTime(WorkEnd) is not { } end ? "始業・終業は 0:00 から 23:59 の間で入力してください。"
            : end <= start ? "終業は始業より後にしてください。"
            : ParseBreaks(Breaks) is null ? "休憩は 12:00-13:00 の形で入力してください。複数あるときは「,」で区切ります。"
            : IsConnectionChanged ? SelectedProvider.Validate()
            : null;
        return Error is null;
    }

    public void WriteTo(AppSettings settings)
    {
        // 画面に出していない種類のチームは、そのまま残す
        settings.Teams = [.. settings.Teams.Where(t => t.Provider != _connection.Provider.Id),
            .. Teams.Select(t => t.ToTeam(_connection.Provider.Id))];
        settings.Provider = SelectedProvider.Id;
        foreach (var provider in Providers.Where(p => p.Fields.Count > 0)) settings.Connections[provider.Id] = provider.ToValues();
        settings.Theme = Theme;
        settings.Work = new WorkSettings
        {
            NonWorkingWeekdays = [.. Weekdays.Where(w => w.IsSelected).Select(w => w.Day)],
            // Validate で確かめてあるので、値は必ずある
            WorkStart = ToTime(WorkStart)!.Value,
            WorkEnd = ToTime(WorkEnd)!.Value,
            Breaks = ParseBreaks(Breaks) ?? [],
        };
    }

    private static string FormatBreaks(IEnumerable<BreakTime> breaks) =>
        string.Join(", ", breaks.Select(b => string.Create(CultureInfo.InvariantCulture, $"{b.Start:H\\:mm}-{b.End:H\\:mm}")));

    // 日本語入力のままでも通るよう、全角の数字と記号も受け付ける
    private static List<BreakTime>? ParseBreaks(string text)
    {
        var result = new List<BreakTime>();
        var normalized = text.Normalize(NormalizationForm.FormKC);
        foreach (var part in normalized.Split([',', '、'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var ends = part.Split('-', '–', '〜', '~');
            if (ends.Length != 2 || !TryParseTime(ends[0], out var start) || !TryParseTime(ends[1], out var end) || end <= start) return null;
            result.Add(new BreakTime(start, end));
        }
        return result;
    }

    private static TimeOnly? ToTime(TimeSpan? time) =>
        time is { Ticks: >= 0 and < TimeSpan.TicksPerDay } t ? TimeOnly.FromTimeSpan(t) : null;

    private static bool TryParseTime(string text, out TimeOnly time) =>
        TimeOnly.TryParseExact(text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    [RelayCommand(CanExecute = nameof(CanSignOut))]
    private async Task SignOutAsync()
    {
        try
        {
            // 入力欄は書き換えられていることがあるので、接続に使った設定でサインアウトする
            await _connection.Provider.SignOutAsync(Providers.First(p => p.Id == _connection.Provider.Id).Original);
            IsSignedOut = true;
            CanSignOut = false;
            SignInText = "サインアウトしました";
        }
        catch (Exception ex)
        {
            Error = $"サインアウトできませんでした。{ex.Message}";
        }
    }

    [RelayCommand]
    private void AddTeam()
    {
        var team = new TeamEditor(new Team { Name = "新しいチーム" });
        Teams.Add(team);
        SelectedTeam = team;
    }

    [RelayCommand(CanExecute = nameof(HasTeam))]
    private void RemoveTeam()
    {
        var index = Teams.IndexOf(SelectedTeam!);
        Teams.RemoveAt(index);
        SelectedTeam = Teams.Count == 0 ? null : Teams[Math.Min(index, Teams.Count - 1)];
    }

    [RelayCommand(CanExecute = nameof(HasTeam))]
    private void MoveTeamUp() => Move(Teams, SelectedTeam!, -1);

    [RelayCommand(CanExecute = nameof(HasTeam))]
    private void MoveTeamDown() => Move(Teams, SelectedTeam!, 1);

    [RelayCommand]
    private void RemoveMember(MemberEditor member) => SelectedTeam?.Members.Remove(member);

    [RelayCommand]
    private void MoveMemberUp(MemberEditor member) => Move(SelectedTeam!.Members, member, -1);

    [RelayCommand]
    private void MoveMemberDown(MemberEditor member) => Move(SelectedTeam!.Members, member, 1);

    private string AddMember(UserInfo user)
    {
        // 検索欄は、チームを選んでいるときだけ出している
        var members = SelectedTeam!.Members;
        if (members.Any(m => m.UserId == user.UserId || (user.Mail.Length > 0 && m.Mail.Equals(user.Mail, StringComparison.OrdinalIgnoreCase)))) return $"{user.DisplayName} は登録済みです。";
        members.Add(new MemberEditor(TeamMember.From(user)));
        return $"{user.DisplayName} を追加しました。";
    }

    private static void Move<T>(ObservableCollection<T> list, T item, int direction)
    {
        var from = list.IndexOf(item);
        var to = from + direction;
        if (from >= 0 && to >= 0 && to < list.Count) list.Move(from, to);
    }
}

/// <summary>予定表の種類 1 つ分の接続の設定。入力欄は種類が宣言した項目から作る。</summary>
public sealed class ProviderEditor(ICalendarProvider provider, IReadOnlyDictionary<string, string> values)
{
    public string Id => provider.Id;
    public string Name => provider.Name;
    public string Description => provider.Description;
    public IReadOnlyDictionary<string, string> Original => values;
    public IReadOnlyList<ConnectionFieldEditor> Fields { get; } =
        [.. provider.Fields.Select(f => new ConnectionFieldEditor(f, values.GetValueOrDefault(f.Key) ?? ""))];

    public bool IsChanged => Fields.Any(f => f.Value.Trim() != (values.GetValueOrDefault(f.Key) ?? ""));

    public string? Validate() => provider.Validate(ToValues());
    public Dictionary<string, string> ToValues() => Fields.ToDictionary(f => f.Key, f => f.Value.Trim());
}

public sealed partial class ConnectionFieldEditor(ConnectionField definition, string value) : ObservableObject
{
    public string Key => definition.Key;
    public string Label => definition.Label;
    public string Hint => definition.Hint;
    public bool IsSwitch => definition.IsSwitch;
    public bool IsText => !IsSwitch;
    [ObservableProperty] public partial string Value { get; set; } = value;

    public bool IsOn
    {
        get => Value == ConnectionField.On;
        set => Value = value ? ConnectionField.On : "";
    }
}

public sealed partial class TeamEditor : ObservableObject
{
    public TeamEditor(Team team)
    {
        Id = team.Id;
        Name = team.Name;
        Members = [.. team.Members.Select(m => new MemberEditor(m))];
    }

    public Guid Id { get; }
    [ObservableProperty] public partial string Name { get; set; }
    public ObservableCollection<MemberEditor> Members { get; }

    public Team ToTeam(string provider) => new() { Id = Id, Provider = provider, Name = Name.Trim(), Members = [.. Members.Select(m => m.ToMember())] };
}

public sealed partial class MemberEditor(TeamMember member) : ObservableObject
{
    public string UserId => member.UserId;
    public string Mail => member.Mail;
    public string DirectoryName => member.DirectoryName;
    [ObservableProperty] public partial string DisplayName { get; set; } = member.DisplayName;

    public TeamMember ToMember() => new()
    {
        UserId = member.UserId,
        Mail = member.Mail,
        DirectoryName = member.DirectoryName,
        DisplayName = DisplayName.Trim(),
    };
}

public sealed partial class WeekdayOption(DayOfWeek day, bool isSelected) : ObservableObject
{
    public DayOfWeek Day => day;
    public string Label => CultureInfo.GetCultureInfo("ja-JP").DateTimeFormat.GetShortestDayName(day);
    [ObservableProperty] public partial bool IsSelected { get; set; } = isSelected;
}
