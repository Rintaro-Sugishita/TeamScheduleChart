using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FrostNova.TimeRangeChart.TimeRangeHelpers;
using TeamScheduleChart.Core;

namespace TeamScheduleChart.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    /// <summary>日表示の前後移動で、隠す日を飛ばして探す上限。</summary>
    private const int MaxSkipDays = 31;

    /// <summary>新しい予定の開始時刻をそろえる単位。</summary>
    private static readonly TimeSpan NewEventStep = TimeSpan.FromMinutes(30);

    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly ScheduleService _service;
    private readonly CalendarConnector _connector;
    private readonly CalendarConnection _connection;
    private readonly IWorkCalendarProvider _calendars;
    private readonly TeamMember _me;

    private CancellationTokenSource _loading = new();
    private MemberSchedule?[] _results = [];
    private DateTimeOffset? _blockedUntil;
    private bool _started;
    private bool _isDragging;
    private bool _renderPending;

    private CancellationTokenSource? _connecting;

    /// <summary>設定が変わり、いまの接続が古くなったか。</summary>
    private bool _isOutdated;

    /// <summary>まだ接続していない状態で作る。</summary>
    public MainViewModel(AppSettings settings, SettingsStore store, CalendarConnector connector, IWorkCalendarProvider calendars)
        : this(settings, store, connector, calendars,
            CalendarConnection.Disconnected(connector.Current, ConnectionState.SignInRequired, ""))
    {
    }

    private MainViewModel(AppSettings settings, SettingsStore store, CalendarConnector connector,
        IWorkCalendarProvider calendars, CalendarConnection connection)
    {
        _settings = settings;
        _store = store;
        _connector = connector;
        _connection = connection;
        _service = new ScheduleService(connection.Client, connection.Me.UserId, TimeProvider.System, connection.IsReadOnly);
        _calendars = calendars;
        _me = TeamMember.From(connection.Me);
        Calendar = calendars.Load(settings.Work);
        Date = DateOnly.FromDateTime(DateTime.Today);
        Mode = settings.LastViewMode;
        HideNonWorking = settings.HideNonWorkingTimes;
        ReloadTeams(settings.LastTeamId);

        var context = SynchronizationContext.Current;
        _service.Throttled += until => context?.Post(_ =>
        {
            _blockedUntil = until;
            UpdateStatus();
        }, null);
    }

    public ObservableCollection<Team> Teams { get; } = [];
    public IReadOnlyList<EventPalette> Legend => EventPalette.Legend;
    public bool IsSampleData => _connection.Provider.IsSample;

    public bool IsConnected => _connection.State == ConnectionState.Connected;
    public bool IsDisconnected => !IsConnected;

    /// <summary>予定を追加できる接続か。</summary>
    public bool CanCreate => IsConnected && !_connection.IsReadOnly;

    /// <summary>接続の途中か。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(CanConnect), nameof(ApprovalRequest))]
    public partial bool IsConnecting { get; set; }

    [ObservableProperty] public partial string? ConnectionText { get; set; }

    /// <summary>表示の途中で、サインインの期限が切れたか。</summary>
    [ObservableProperty] public partial bool IsSignInExpired { get; set; }

    /// <summary>管理者に接続の承認を頼む文。要らなければ null。</summary>
    public string? ApprovalRequest => _connector.ApprovalRequest;

    public bool IsIdle => !IsConnecting;
    public bool CanConnect => IsIdle && _connection.State is ConnectionState.SignInRequired or ConnectionState.Failed;
    public string ConnectText => _connection.State == ConnectionState.Failed ? "もう一度接続" : "サインイン";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoMembers))]
    public partial Team? SelectedTeam { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMonth), nameof(IsTeamView), nameof(PeriodText),
        nameof(HasNoMembers), nameof(HeaderHeight), nameof(MinRowHeaderWidth))]
    public partial ViewMode Mode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PeriodText))]
    public partial DateOnly Date { get; set; }

    /// <summary>月表示で選べる人。自分がチームにいなくても、自分の月は見られるようにする。</summary>
    [ObservableProperty] public partial IReadOnlyList<TeamMember> People { get; set; } = [];

    /// <summary>月表示で見ている人。</summary>
    [ObservableProperty] public partial TeamMember? SelectedPerson { get; set; }

    [ObservableProperty] public partial bool HideNonWorking { get; set; }
    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty] public partial string StatusText { get; set; } = "";

    /// <summary>設定や WorkManage のデータについての知らせ。</summary>
    [ObservableProperty] public partial string? Notice { get; set; }

    [ObservableProperty] public partial WorkCalendar Calendar { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HiddenTimes))]
    public partial VisibleTimeline? Timeline { get; set; }

    /// <summary>チャートの軸から省く時間帯。</summary>
    public IEnumerable<ITimeRange>? HiddenTimes => Timeline?.HiddenTimes.Select(h => new FixedTimeRange(h.Start, h.End)).ToList();

    [ObservableProperty] public partial IReadOnlyList<IChartRow> Rows { get; set; } = [];
    [ObservableProperty] public partial IList<ITimeRangeRowIndex> NonWorkingTimes { get; set; } = [];


    public bool IsMonth => Mode == ViewMode.Month;
    public bool IsTeamView => !IsMonth;

    // 月表示は 1 か月をなるべく 1 画面に収めるため、行を低くする
    public double RowHeight => IsMonth ? 30 : 46;
    public double HeaderHeight => IsMonth ? 28 : 52;
    public double MinRowHeaderWidth => IsMonth ? 72 : 120;

    public bool HasNoMembers => IsTeamView && SelectedTeam is { Members.Count: 0 };

    public string PeriodText
    {
        get
        {
            var (from, to) = Period;
            if (Mode == ViewMode.Day) return $"{from:yyyy年M月d日 (ddd)}";
            if (Mode == ViewMode.Month) return $"{from:yyyy年M月}";
            var last = to.AddDays(-1);
            return from.Year == last.Year ? $"{from:yyyy年M月d日} – {last:M月d日}" : $"{from:yyyy年M月d日} – {last:yyyy年M月d日}";
        }
    }

    /// <summary>表示する期間 [From, To)。週は月曜から始まる。</summary>
    private (DateOnly From, DateOnly To) Period
    {
        get
        {
            if (Mode == ViewMode.Day) return (Date, Date.AddDays(1));
            if (Mode == ViewMode.Month)
            {
                var first = new DateOnly(Date.Year, Date.Month, 1);
                return (first, first.AddMonths(1));
            }
            var monday = Date.AddDays(-(((int)Date.DayOfWeek + 6) % 7));
            return (monday, monday.AddDays(7));
        }
    }

    public Task StartAsync()
    {
        _started = true;
        return LoadAsync(force: false);
    }

    /// <summary>
    /// 設定で選ばれた予定表に接続し、差し替える画面の中身を返す。利用者が取り消したら null。
    /// 本人もキャッシュも接続ごとに変わるので、使い回さず作り直す。
    /// </summary>
    public async Task<MainViewModel?> ConnectAsync(bool interactive)
    {
        if (IsConnecting) return null;
        var cts = _connecting = new CancellationTokenSource();
        IsConnecting = true;
        ConnectionText = !interactive || _connector.Current.IsSample ? "接続しています…"
            : "ブラウザーが開いたら、サインインしてください。"
            // 承認待ちの画面で止まると、アプリには何も返ってこない
            + (ApprovalRequest is null ? "" : "\n\n「管理者の承認が必要」と表示されたら、管理者が承認するまで先へは進めません。"
                + "その画面にアプリへ戻るリンクがあれば、押すと詳しい理由をここに表示します。無ければ「キャンセル」を押し、管理者に依頼してください。");
        try
        {
            var connection = await _connector.ConnectAsync(interactive, cts.Token);
            return CreateNext(connection);
        }
        catch (OperationCanceledException)
        {
            // 期限切れからのサインインを取り消したときだけ、いま出ている予定を残す
            return IsConnected && !_isOutdated ? null : CreateNext(CalendarConnection.Disconnected(
                _connector.Current, ConnectionState.SignInRequired, "サインインを取り消しました。"));
        }
        finally
        {
            IsConnecting = false;
        }
    }

    private MainViewModel CreateNext(CalendarConnection connection)
    {
        _loading.Cancel();
        return new MainViewModel(_settings, _store, _connector, _calendars, connection)
        {
            Notice = Notice,
            Date = Date,
            ConnectionText = connection.Problem,
        };
    }

    [RelayCommand]
    private void CancelConnect() => _connecting?.Cancel();

    public SettingsViewModel CreateSettingsViewModel() => new(_settings, Calendar, _connection, _connector.Providers);

    public EventEditorViewModel CreateEditor(EventBar bar) => new(bar, _service, _connection.Client);

    /// <summary>新しい予定の追加画面。表示中の期間に今日があれば次の切りのよい時刻、無ければ最初の稼働日の始業から始める。</summary>
    public EventEditorViewModel CreateNew()
    {
        var (from, to) = Period;
        var now = DateTime.Now;
        var today = DateOnly.FromDateTime(now);
        if (today >= from && today < to) return CreateNew(RoundDown(now) + NewEventStep);
        var day = from;
        while (day < to && Calendar.IsNonWorkingDay(day)) day = day.AddDays(1);
        return CreateNew((day < to ? day : from).ToDateTime(Calendar.Start));
    }

    /// <summary>行の空いた所から予定を追加する画面。自分の行でなければ null。</summary>
    /// <param name="axisTime">指した位置の、軸の時刻。</param>
    public EventEditorViewModel? CreateNewAt(IChartRow row, DateTime axisTime)
    {
        var index = Rows.ToList().IndexOf(row);
        var members = ShownMembers;
        if (!CanCreate || index < 0) return null;
        // 月表示の行は日なので、軸からは時刻だけを使う
        if (row is DayRow day) return members is [var person] && person.UserId == _me.UserId ? CreateNew(day.Day.ToDateTime(TimeOnly.FromDateTime(RoundDown(axisTime)))) : null;
        return index < members.Count && members[index].UserId == _me.UserId ? CreateNew(RoundDown(axisTime)) : null;
    }

    private EventEditorViewModel CreateNew(DateTime start) => new(start, start.AddHours(1), _service, _connection.Client);

    private static DateTime RoundDown(DateTime time) => time.AddTicks(-(time.Ticks % NewEventStep.Ticks));

    public ConfirmViewModel CreateResponse(EventBar bar, bool accept) => ConfirmViewModel.Respond(bar, accept, _service);
    public ConfirmViewModel CreateDeletion(EventBar bar) => ConfirmViewModel.Delete(bar, _service);

    public ConfirmViewModel CreateMove(EventBar bar, EventPeriod period) => ConfirmViewModel.Move(bar, period, _service);

    /// <summary>ドラッグの間は行を作り直さない。作り直すと、つかんでいるバーが消えてしまう。</summary>
    public void BeginDrag() => _isDragging = true;

    public void EndDrag()
    {
        _isDragging = false;
        if (_renderPending) Render();
    }

    /// <summary>動かしたバーを元の位置に戻す。</summary>
    public void RestoreBars() => Render();

    /// <summary>変更した時間を手元の予定に反映する。読み直しが終わるまで元の位置に戻って見えないようにする。</summary>
    public void ShowMoved(ScheduleEvent moved, EventPeriod period) =>
        _results = [.. _results.Select(r => r is null ? null : r with
        {
            Events = [.. r.Events.Select(e => e.Id == moved.Id ? e with { Start = period.Start, End = period.End } : e)],
        })];

    /// <summary>予定を変えた後に読み直す。読み終わるまでは元の予定を出したままにする。</summary>
    public Task ReloadChangedAsync() => LoadAsync(force: false, keepShown: true);

    /// <summary>設定画面で保存した内容を反映する。</summary>
    public Task ApplySettingsAsync(SettingsViewModel edited)
    {
        edited.WriteTo(_settings);
        if (edited.NeedsReconnect)
        {
            _isOutdated = true;
            // 接続し直すと画面の中身ごと作り直すので、ここでは保存だけする
            Save();
            return Task.CompletedTask;
        }
        Calendar = _calendars.Load(_settings.Work);
        // 選び直しで読み込みが二重に走らないようにする
        _started = false;
        ReloadTeams(SelectedTeam?.Id);
        _started = true;
        Save();
        return LoadAsync(force: false);
    }

    public void Save()
    {
        _settings.LastTeamId = SelectedTeam?.Id;
        _settings.LastViewMode = Mode;
        _settings.HideNonWorkingTimes = HideNonWorking;
        _store.Save(_settings);
    }

    private void ReloadTeams(Guid? selectedId)
    {
        Teams.Clear();
        foreach (var team in _settings.Teams.Where(t => t.Provider == _connection.Provider.Id)) Teams.Add(team);
        SelectedTeam = Teams.FirstOrDefault(t => t.Id == selectedId) ?? Teams.FirstOrDefault();
        OnPropertyChanged(nameof(HasNoMembers));
    }

    partial void OnSelectedTeamChanged(Team? value)
    {
        // 一覧を差し替えると選択がいったん外れるので、選び直すまで読み込まない
        var started = _started;
        _started = false;
        var previous = SelectedPerson?.UserId ?? _me.UserId;
        var members = value?.Members ?? [];
        People = members.Any(m => m.UserId == _me.UserId) ? [.. members] : [_me, .. members];
        SelectedPerson = People.FirstOrDefault(p => p.UserId == previous) ?? People.First(p => p.UserId == _me.UserId);
        _started = started;
        _ = LoadAsync(force: false);
    }

    partial void OnSelectedPersonChanged(TeamMember? value)
    {
        if (IsMonth) _ = LoadAsync(force: false);
    }

    partial void OnModeChanged(ViewMode value)
    {
        // チャートは行を受け取ったときの高さで並べるので、行より先に知らせる
        OnPropertyChanged(nameof(RowHeight));
        _ = LoadAsync(force: false);
    }
    partial void OnDateChanged(DateOnly value) => _ = LoadAsync(force: false);
    partial void OnHideNonWorkingChanged(bool value) => Render();

    [RelayCommand]
    private Task ReloadAsync() => LoadAsync(force: true);

    [RelayCommand]
    private void GoToday() => Date = DateOnly.FromDateTime(DateTime.Today);

    [RelayCommand(AllowConcurrentExecutions = false)]
    private Task GoPreviousAsync() => MoveAsync(-1);

    [RelayCommand(AllowConcurrentExecutions = false)]
    private Task GoNextAsync() => MoveAsync(1);

    /// <summary>見出しか行の日付から、その日の日表示を開く。</summary>
    public void OpenDay(DateOnly day)
    {
        _started = false;
        Date = day;
        Mode = ViewMode.Day;
        _started = true;
        _ = LoadAsync(force: false);
    }

    private async Task MoveAsync(int direction)
    {
        if (Mode != ViewMode.Day)
        {
            Date = IsMonth ? Date.AddMonths(direction) : Date.AddDays(7 * direction);
            return;
        }

        var team = SelectedTeam;
        var origin = Date;
        var target = origin.AddDays(direction);
        var members = ShownMembers;
        if (HideNonWorking && members.Count > 0)
        {
            for (var i = 0; i < MaxSkipDays && Calendar.IsNonWorkingDay(target); i++)
            {
                var day = target;
                var schedules = await Task.WhenAll(members.Select(m =>
                    _service.GetAsync(m, day, day.AddDays(1), force: false, CancellationToken.None)));
                // 調べている間に別の操作があれば、そちらを優先する
                if (SelectedTeam != team || Date != origin || Mode != ViewMode.Day) return;
                if (schedules.Any(s => s.Events.Count > 0)) break;
                target = target.AddDays(direction);
            }
        }
        Date = target;
    }

    /// <summary>予定を表示する人。月表示では 1 人だけになる。チームが無ければ自分だけを出す。</summary>
    private IReadOnlyList<TeamMember> ShownMembers =>
        !IsMonth ? SelectedTeam?.Members ?? [_me] : SelectedPerson is { } person ? [person] : [];

    private async Task LoadAsync(bool force, bool keepShown = false)
    {
        if (!_started || IsDisconnected) return;
        _loading.Cancel();
        var cts = _loading = new CancellationTokenSource();
        var members = ShownMembers;
        var (from, to) = Period;

        // 持っている分を先に出し、取得できた人から置き換える
        if (!keepShown) _results = [.. members.Select(m => _service.Peek(m, from, to))];
        IsLoading = true;
        Render();
        try
        {
            await Task.WhenAll(members.Select(async (member, i) =>
            {
                var result = await _service.GetAsync(member, from, to, force, cts.Token);
                if (cts.IsCancellationRequested) return;
                _results[i] = result;
                Render();
            }));
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (cts.IsCancellationRequested) return;
        IsLoading = false;
        _blockedUntil = null;
        IsSignInExpired = _results.Any(r => r?.NeedsSignIn == true);
        UpdateStatus();
    }

    private void Render()
    {
        if (!_started) return;
        _renderPending = _isDragging;
        if (_isDragging) return;
        var members = ShownMembers;
        if (members.Count != _results.Length) return;

        var (from, to) = Period;
        var days = Enumerable.Range(0, to.DayNumber - from.DayNumber).Select(from.AddDays).ToList();
        var events = _results.SelectMany(r => r?.Events ?? []).ToList();
        if (IsMonth) RenderMonth(days, events);
        else RenderTeam(members, days, events);
        UpdateStatus();
    }

    private void RenderTeam(IReadOnlyList<TeamMember> members, List<DateOnly> days, List<ScheduleEvent> events)
    {
        var timeline = VisibleTimeline.Build(days, Calendar, events, HideNonWorking, keepAllDays: Mode == ViewMode.Day);
        NonWorkingTimes = CreateNonWorkingTimes(timeline, members.Select(_ => TimeSpan.Zero));
        Timeline = timeline;
        Rows = [.. members.Select((m, i) => new MemberRow(m, i, _results[i], CreateBars(
            (_results[i]?.Events ?? []).Select(e => (e, e.Start, e.End)), timeline, _ => TimeSpan.Zero, i)))];
    }

    private void RenderMonth(List<DateOnly> days, List<ScheduleEvent> events)
    {
        var grid = MonthGrid.Build(days, Calendar, events, HideNonWorking);
        NonWorkingTimes = CreateNonWorkingTimes(grid.Timeline, grid.Days.Select(grid.ShiftOf));
        Timeline = grid.Timeline;
        Rows = [.. grid.Days.Select((day, i) =>
        {
            var slices = events.Select(e => (Event: e, Part: grid.Slice(e, day))).Where(x => x.Part is not null)
                .Select(x => (x.Event, x.Part!.Start, x.Part.End));
            return new DayRow(day, Calendar.IsNonWorkingDay(day), i > 0 && WeekOf(day) != WeekOf(grid.Days[i - 1]),
                CreateBars(slices, grid.Timeline, row => grid.ShiftOf(grid.Days[row]), i));
        })];

        // 月曜から始まる週の通し番号（DayNumber 0 は月曜）
        static int WeekOf(DateOnly day) => day.DayNumber / 7;
    }

    /// <param name="slices">予定と、そのうち行に出す部分の時間帯（軸の時刻）。</param>
    /// <param name="shiftOf">行ごとの、軸の時刻に足すと実際の時刻になる差。</param>
    private List<EventBar> CreateBars(IEnumerable<(ScheduleEvent Event, DateTime Start, DateTime End)> slices,
        VisibleTimeline timeline, Func<int, TimeSpan> shiftOf, int row)
    {
        var bars = new List<EventBar>();
        foreach (var (e, start, end) in slices)
        {
            // 長さ 0 の予定も見えるよう、15 分の幅で描く
            var barEnd = end > start ? end : start.AddMinutes(15);
            // 軸の外へはみ出すと、左の色帯やタイトルが見えなくなる
            var from = start > timeline.Start ? start : timeline.Start;
            var to = barEnd < timeline.End ? barEnd : timeline.End;
            if (timeline.VisibleLength(from, to) > TimeSpan.Zero)
                bars.Add(new EventBar(e, from, to, timeline, shiftOf, row, IsMonth));
        }
        foreach (var bar in bars)
        {
            var next = bars.Where(b => b != bar && b.StartTime >= bar.EndTime).Select(b => b.StartTime);
            // 省いた箇所や翌日へはみ出すと、別の時刻の予定に見えてしまう
            var limit = next.Append(timeline.Segments.First(s => bar.StartTime < s.End).End).Min();
            bar.LabelHours = timeline.VisibleLength(bar.StartTime, limit > bar.EndTime ? limit : bar.EndTime).TotalHours;
        }
        return bars;
    }

    /// <param name="shifts">行ごとの、軸の時刻に足すと実際の時刻になる差。</param>
    private List<ITimeRangeRowIndex> CreateNonWorkingTimes(VisibleTimeline timeline, IEnumerable<TimeSpan> shifts) =>
        [.. shifts.SelectMany((shift, row) => timeline.NonWorkingRanges(Calendar, shift)
            .Select(r => new FixedTimeRange(r.Start, r.End) { RowIndex = row }))];

    private void UpdateStatus()
    {
        if (IsLoading)
        {
            StatusText = _blockedUntil is { } until && until > DateTimeOffset.Now
                ? $"要求数の制限を受けたため、{until.LocalDateTime:H:mm:ss} まで待っています…"
                : "予定を読み込んでいます…";
            return;
        }
        var failed = _results.Count(r => r?.Error is not null);
        var oldest = _results.Min(r => r?.FetchedAt);
        var parts = new List<string>();
        if (oldest is { } at) parts.Add($"{at.LocalDateTime:H:mm} 時点の予定");
        // 月表示の行には人の状態を出す場所がないので、ここに出す
        if (IsMonth && failed > 0) parts.Add($"取得に失敗しました。{_results[0]!.Error}");
        else if (failed > 0) parts.Add($"{failed} 人の取得に失敗");
        if (IsMonth && _results is [{ Error: null, IsLimited: true }]) parts.Add("空き時間のみ");
        if (IsTeamView && SelectedTeam is null) parts.Add("設定でチームを登録できます");
        if (Timeline?.AllDaysHidden == true) parts.Add("この期間はすべて非稼働日です");
        if (Calendar.Warning is { } warning) parts.Add(warning);
        StatusText = string.Join("　", parts);
    }
}
