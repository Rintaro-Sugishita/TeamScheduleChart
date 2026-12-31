using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using FrostNova.TimeRangeChart;
using TeamScheduleChart.Core;

namespace TeamScheduleChart.ViewModels;

/// <summary>チャートに置く予定 1 件。StartTime / EndTime は軸の時刻で、月表示では行の日のぶんだけ実際の時刻とずれる。</summary>
public sealed partial class EventBar : TimeRange
{
    private const int MaxAttendees = 10;

    /// <summary>バーの外側のすき間と、左の色帯の幅。タイトルを置ける幅から除く。</summary>
    private const double Inset = 7;

    private const int MaxBodyLength = 300;

    private const double ResponseMarkWidth = 17;

    /// <summary>これより狭いバーに伸縮用の端を置くと、つかんで移動できる場所がなくなる。</summary>
    private const double MinResizableWidth = 26;

    private readonly Func<int, TimeSpan> _shiftOf;
    private readonly EventPeriod _before;
    private readonly double _visibleHours;

    /// <param name="shiftOf">行ごとの、軸の時刻に足すと実際の時刻になる差（月表示で使う）。</param>
    public EventBar(ScheduleEvent e, DateTime start, DateTime end, VisibleTimeline timeline,
        Func<int, TimeSpan> shiftOf, int row, bool isMonth)
        : base(start, end)
    {
        Event = e;
        RowIndex = row;
        _shiftOf = shiftOf;
        _before = Position;
        _visibleHours = timeline.VisibleLength(start, end).TotalHours;
        IsCompact = isMonth;
        IgnoreNonWorkingTimes = true;
        CanDrag = CanExpandSpan = timeline.CanDrag(e, shiftOf(row));
        // 月表示の行は日なので動かせる。ほかの表示の行は人なので動かせない
        CanDragTasksBetweenRows = isMonth;

        var palette = EventPalette.For(e);
        // 自分で変えられる予定は、同じ色味のまま濃くして見分けられるようにする
        Fill = e.CanEdit ? palette.StrongFill : palette.Fill;
        Stripe = palette.Stripe;
    }

    public ScheduleEvent Event { get; }

    /// <summary>行の低い月表示か。タイトルを 1 行に収める。</summary>
    public bool IsCompact { get; }

    /// <summary>ドラッグで動かした先の時間帯。動いていなければ null。</summary>
    public EventPeriod? DroppedPeriod => VisibleTimeline.Drop(Event, _before, Position);

    /// <summary>今ある行と位置を、実際の時刻に直したもの。</summary>
    private EventPeriod Position => new(false, StartTime + _shiftOf(RowIndex), EndTime + _shiftOf(RowIndex));

    /// <summary>端をつかんで伸縮できるか。</summary>
    [ObservableProperty] public partial bool HasHandles { get; private set; }

    /// <summary>1 時間の幅に合わせて、タイトルと端の置き方を決める。</summary>
    public void SetHourWidth(double hourWidth)
    {
        LabelWidth = Math.Max(0, LabelHours * hourWidth - Inset);
        HasHandles = CanExpandSpan && _visibleHours * hourWidth >= MinResizableWidth;
    }

    /// <summary>タイトルを置ける幅（時間）。同じ行の次の予定か、その日の終わりまで空きを使う。</summary>
    public double LabelHours { get; set; }

    /// <summary>タイトルを置ける幅。短い予定では、バーの右の空きにはみ出して書く。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LabelTrimming), nameof(ShowsResponse))]
    public partial double LabelWidth { get; private set; }

    /// <summary>1、2 文字しか入らない幅では、「…」より文字そのものを出すほうが手がかりになる。</summary>
    public TextTrimming LabelTrimming => LabelWidth - (ShowsResponse ? ResponseMarkWidth : 0) < 40 ? TextTrimming.None : TextTrimming.CharacterEllipsis;

    public Brush Fill { get; }
    public Brush Stripe { get; }
    public string Title => Event.DisplayTitle;
    public string StatusText => EventPalette.For(Event).Label;

    /// <summary>自分が招待された予定への返事。ほかの予定では None。</summary>
    public ResponseStatus Response => Event.Kind == EventKind.Invited ? Event.Response : ResponseStatus.None;

    public bool NeedsResponse => Response == ResponseStatus.NotResponded;

    /// <summary>返事の印を出すか。狭いバーではタイトルを優先し、返事をしていないものだけに出す。</summary>
    public bool ShowsResponse => NeedsResponse || (Response != ResponseStatus.None && LabelWidth >= 60);

    public string? ResponseText => Response switch
    {
        ResponseStatus.NotResponded => "まだ返事をしていません",
        ResponseStatus.Accepted => "参加と返事済み",
        ResponseStatus.Tentative => "仮の参加と返事済み",
        ResponseStatus.Declined => "不参加と返事済み",
        _ => null,
    };

    public bool HasMenu => Event.CanDelete;
    public bool CanRespond => Event.CanRespond;
    public bool CanEdit => Event.CanEdit;

    /// <summary>メニューに「編集」の代わりに「詳細」を出すか。</summary>
    public bool IsDetailsOnly => !CanEdit;
    public string DeleteText => Event.Kind == EventKind.Organized ? "会議をキャンセル…" : "削除…";

    public string TimeText => Format(new EventPeriod(Event.IsAllDay, Event.Start, Event.End));

    public static string Format(EventPeriod period)
    {
        var start = period.Start;
        // 終日の予定の終了は翌日 0:00 なので、最終日に直して示す
        var end = period.IsAllDay ? period.End.AddDays(-1) : period.End;
        if (period.IsAllDay)
        {
            return end.Date <= start.Date ? $"{start:M/d (ddd)} 終日" : $"{start:M/d (ddd)} – {end:M/d (ddd)} 終日";
        }
        return end.Date == start.Date
            ? $"{start:M/d (ddd) H:mm} – {end:H:mm}"
            : $"{start:M/d (ddd) H:mm} – {end:M/d (ddd) H:mm}";
    }

    public string? Location => string.IsNullOrWhiteSpace(Event.Location) ? null : Event.Location;

    /// <summary>主催者。参加者がいない予定では出さない。</summary>
    public string? Organizer => Event.Attendees.Count > 0 ? Event.Organizer : null;

    public string? AttendeesText => Event.Attendees.Count switch
    {
        0 => null,
        <= MaxAttendees => string.Join("、", Event.Attendees.Select(a => a.Name)),
        var n => string.Join("、", Event.Attendees.Take(MaxAttendees).Select(a => a.Name)) + $" ほか {n - MaxAttendees} 人",
    };

    public string? BodyText
    {
        get
        {
            var body = Event.Body?.Trim();
            if (string.IsNullOrEmpty(body)) return null;
            return body.Length <= MaxBodyLength ? body : body[..MaxBodyLength] + "…";
        }
    }
}

/// <summary>予定の状態ごとの色。凡例と同じものを使う。配色を切り替えると、表示中の予定の色もその場で変わる。</summary>
public sealed record EventPalette(string Label, Brush Fill, Brush StrongFill, Brush Stripe)
{
    private static readonly List<(SolidColorBrush Brush, Color Light, Color Dark)> Colors = [];

    private static readonly EventPalette Busy = Create("予定あり", ["#DCE8FF", "#9CBFFF", "#2F6FED"], ["#26344D", "#34599A", "#5B93FF"]);
    private static readonly EventPalette Tentative = Create("仮の予定", ["#FFF0CC", "#FFD366", "#D99A00"], ["#3B321E", "#7A5C14", "#E0A82E"]);
    private static readonly EventPalette OutOfOffice = Create("外出・休暇", ["#F0E3FB", "#D3AEF2", "#8B46C9"], ["#362A45", "#684291", "#B07BE8"]);
    private static readonly EventPalette Elsewhere = Create("他の場所で勤務", ["#D9F3F1", "#8FDAD3", "#178F87"], ["#1D3B3A", "#1F6F69", "#35B8AE"]);
    private static readonly EventPalette Free = Create("空き時間", ["#E4F4E8", "#A3DBB3", "#3E9B5F"], ["#223829", "#2F6B44", "#5DBB7E"]);
    private static readonly EventPalette Hidden = Create("内容は非公開", ["#E7EAEF", "#C3CAD5", "#8791A0"], ["#2E333B", "#4A525E", "#8791A0"]);

    public static IReadOnlyList<EventPalette> Legend { get; } =
        [Busy with { Label = "濃い色は変更できる", Fill = Busy.StrongFill }, Busy, Tentative, OutOfOffice, Elsewhere, Free, Hidden];

    public static EventPalette For(ScheduleEvent e) => e.Status switch
    {
        // 外出と空き時間は、内容が分からなくても都合を判断する手がかりになるので色を優先する
        BusyStatus.OutOfOffice => OutOfOffice,
        BusyStatus.Free => Free,
        _ when e.Title is null && (e.IsPrivate || !e.IsDetailed) => Hidden,
        BusyStatus.Tentative => Tentative,
        BusyStatus.WorkingElsewhere => Elsewhere,
        _ => Busy,
    };

    public static void UseColors(bool isDark)
    {
        foreach (var (brush, light, dark) in Colors) brush.Color = isDark ? dark : light;
    }

    /// <param name="light">淡い地、濃い地、帯の色。dark も同じ順。</param>
    private static EventPalette Create(string label, string[] light, string[] dark) =>
        new(label, Brush(light[0], dark[0]), Brush(light[1], dark[1]), Brush(light[2], dark[2]));

    // 後から色を変えるので、Freeze しない
    private static SolidColorBrush Brush(string light, string dark)
    {
        var lightColor = (Color)ColorConverter.ConvertFromString(light);
        var brush = new SolidColorBrush(lightColor);
        Colors.Add((brush, lightColor, (Color)ColorConverter.ConvertFromString(dark)));
        return brush;
    }
}
