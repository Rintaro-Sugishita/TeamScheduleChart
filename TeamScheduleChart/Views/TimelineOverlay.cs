using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FrostNova.TimeRangeChart.Wpf;
using TeamScheduleChart.Core;

namespace TeamScheduleChart.Views;

/// <summary>
/// チャートに重ねて、時間軸の見出し・日の境目・省いた箇所・現在時刻を描く。
/// 時刻の位置はチャートに聞き、ここでは描くだけにする。
/// </summary>
public sealed class TimelineOverlay : FrameworkElement
{
    private const double DayRowHeight = 28;
    private const double MinHourLabelSpacing = 24;

    private static readonly CultureInfo Japanese = CultureInfo.GetCultureInfo("ja-JP");
    private static readonly Typeface Regular = new(new FontFamily("Yu Gothic UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface Bold = new(new FontFamily("Yu Gothic UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    // 地の色が変わるのは配色を切り替えたときなので、これをきっかけに全体を描き直す
    private static readonly DependencyProperty SurfaceProperty = DependencyProperty.Register(
        "Surface", typeof(Brush), typeof(TimelineOverlay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TimelineProperty = DependencyProperty.Register(
        nameof(Timeline), typeof(VisibleTimeline), typeof(TimelineOverlay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CalendarProperty = DependencyProperty.Register(
        nameof(Calendar), typeof(WorkCalendar), typeof(TimelineOverlay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowsDaysProperty = DependencyProperty.Register(
        nameof(ShowsDays), typeof(bool), typeof(TimelineOverlay),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ChartProperty = DependencyProperty.Register(
        nameof(Chart), typeof(GridTimeRangeChart), typeof(TimelineOverlay), new PropertyMetadata(null));

    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(30) };
    private Geometry _drawnGeometry;

    /// <summary>チャート本体の位置、軸の左端の位置、全体の大きさ。変わったときだけ描き直す。</summary>
    private readonly record struct Geometry(Rect Body, double Left, double ContentWidth, double ContentHeight);

    public TimelineOverlay()
    {
        ClipToBounds = true;
        SetResourceReference(SurfaceProperty, "Brush.Surface");
        Loaded += (_, _) => { LayoutUpdated += OnLayoutUpdated; _clock.Start(); };
        Unloaded += (_, _) => { LayoutUpdated -= OnLayoutUpdated; _clock.Stop(); };
        _clock.Tick += (_, _) => InvalidateVisual();
    }

    public VisibleTimeline? Timeline { get => (VisibleTimeline?)GetValue(TimelineProperty); set => SetValue(TimelineProperty, value); }
    public WorkCalendar? Calendar { get => (WorkCalendar?)GetValue(CalendarProperty); set => SetValue(CalendarProperty, value); }

    /// <summary>見出しに日付を出すか。月表示では日が行になり、軸には時刻だけがあるので出さない。</summary>
    public bool ShowsDays { get => (bool)GetValue(ShowsDaysProperty); set => SetValue(ShowsDaysProperty, value); }

    private double DayRow => ShowsDays ? DayRowHeight : 0;

    public GridTimeRangeChart? Chart { get => (GridTimeRangeChart?)GetValue(ChartProperty); set => SetValue(ChartProperty, value); }

    /// <summary>見出しの日付がクリックされた。</summary>
    public event Action<DateOnly>? DayClicked;

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (ReadGeometry() != _drawnGeometry) InvalidateVisual();
    }

    private Geometry ReadGeometry() =>
        Chart is not { } chart || !IsVisible || chart.GetViewportBounds(this) is not { Width: > 0 } body || !(chart.ContentWidth > 0)
            ? default : new Geometry(body, chart.TimeToX(chart.StartTime), chart.ContentWidth, chart.ContentHeight);

    // 見出しだけがクリックを受け、チャートの上は素通しする
    protected override HitTestResult? HitTestCore(PointHitTestParameters parameters)
    {
        var body = _drawnGeometry.Body;
        var p = parameters.HitPoint;
        return p.Y < Math.Min(DayRow, body.Top) && p.X >= body.Left && p.X <= body.Right
            ? new PointHitTestResult(this, p) : null;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (Timeline is not { } timeline || Chart is null) return;
        var time = Chart.XToTime(e.GetPosition(this).X - _drawnGeometry.Body.Left);
        if (timeline.Segments.LastOrDefault(s => s.Start <= time) is { } segment) DayClicked?.Invoke(DateOnly.FromDateTime(segment.Start));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var g = _drawnGeometry = ReadGeometry();
        if (Timeline is not { } timeline || Chart is not { } chart || g.Body.Width <= 0) return;

        var body = g.Body;
        var headerHeight = body.Top;
        var hourWidth = g.ContentWidth / timeline.Length.TotalHours;
        var bottom = body.Top + Math.Min(body.Height, g.ContentHeight);
        double X(DateTime time) => Math.Round(body.Left + chart.TimeToX(time));

        dc.PushClip(new RectangleGeometry(new Rect(body.Left, 0, body.Width, Math.Max(0, bottom))));
        dc.DrawRectangle((Brush?)GetValue(SurfaceProperty), null, new Rect(body.Left, 0, body.Width, headerHeight));

        var dayLine = new Pen(Color("DayLine"), 1.5);
        var gapLine = new Pen(Color("DayLine"), 1.5) { DashStyle = new DashStyle([2, 2], 0) };
        var today = DateTime.Today;
        foreach (var day in timeline.Segments.GroupBy(s => s.Start.Date))
        {
            var left = X(day.First().Start);
            var right = X(day.Last().End);
            if (right < body.Left || left > body.Right) continue;

            var isToday = ShowsDays && day.Key == today;
            if (isToday) dc.DrawRectangle(Color("TodayBand"), null, new Rect(left, 0, Math.Max(0, right - left), headerHeight));
            if (ShowsDays) DrawDayLabel(dc, day.Key, Math.Max(left, body.Left), right, isToday);

            var previousLabelRight = double.NegativeInfinity;
            foreach (var segment in day)
            {
                DrawHourLabels(dc, segment, X(segment.Start), hourWidth, headerHeight, ref previousLabelRight);
                if (segment != day.First())
                {
                    var x = X(segment.Start);
                    dc.DrawLine(gapLine, new Point(x, DayRow), new Point(x, bottom));
                }
            }
            if (left > body.Left) dc.DrawLine(dayLine, new Point(left, 0), new Point(left, bottom));
        }
        dc.DrawLine(new Pen(Color("HeaderLine"), 1), new Point(body.Left, headerHeight - 0.5), new Point(body.Right, headerHeight - 0.5));

        var now = DateTime.Now;
        if (ShowsDays && timeline.Contains(now))
        {
            var x = X(now);
            dc.DrawLine(new Pen(Color("Now"), 1.5), new Point(x, headerHeight), new Point(x, bottom));
            dc.DrawEllipse(Color("Now"), null, new Point(x, headerHeight), 4, 4);
        }
        dc.Pop();
    }

    // 横にスクロールしても何日か分かるよう、日の名前は見えている範囲の左端に寄せる
    private void DrawDayLabel(DrawingContext dc, DateTime day, double left, double right, bool isToday)
    {
        var brush = Color(isToday ? "Accent" : Calendar?.IsNonWorkingDay(DateOnly.FromDateTime(day)) == true ? "Holiday" : "Text");
        var text = Format(day.ToString("M/d (ddd)", Japanese), Bold, 14, brush);
        if (text.Width > right - left - 10) text = Format(day.ToString("%d", Japanese), Bold, 14, brush);
        if (text.Width > right - left - 4) return;
        dc.DrawText(text, new Point(left + 7, (DayRowHeight - text.Height) / 2 + 1));
    }

    private void DrawHourLabels(DrawingContext dc, TimelineSegment segment, double left, double hourWidth,
        double headerHeight, ref double previousRight)
    {
        var step = new[] { 1, 2, 3, 6, 12 }.First(s => s * hourWidth >= MinHourLabelSpacing || s == 12);
        for (var i = 0; i < segment.Length.TotalHours; i++)
        {
            var hour = segment.Start.AddHours(i).Hour;
            // 時間帯の先頭は必ず出し、あとは切りのよい時刻だけを出す
            if (i > 0 && hour % step != 0) continue;
            var text = Format(hour.ToString(Japanese), Regular, 12, Color("TextSub"));
            var x = Math.Round(left + i * hourWidth) + 4;
            if (x < previousRight + 5) continue;
            dc.DrawText(text, new Point(x, DayRow + (headerHeight - DayRow - text.Height) / 2 - 1));
            previousRight = x + text.Width;
        }
    }

    private FormattedText Format(string text, Typeface face, double size, Brush brush) =>
        new(text, Japanese, FlowDirection.LeftToRight, face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private Brush Color(string name) => (Brush)FindResource("Brush." + name);
}
