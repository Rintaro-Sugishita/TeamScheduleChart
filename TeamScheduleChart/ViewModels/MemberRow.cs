using System.Windows.Media;
using TeamScheduleChart.Core;

namespace TeamScheduleChart.ViewModels;

/// <summary>チャートの 1 行。</summary>
public interface IChartRow
{
    IReadOnlyList<EventBar> Bars { get; }
}

/// <summary>日表示と週表示の 1 行（メンバー 1 人）。</summary>
public sealed class MemberRow : IChartRow
{
    private static readonly Brush[] AvatarBrushes =
        [.. new[] { "#3B6FD4", "#B4532A", "#2E8560", "#8A4FB5", "#A33F63", "#4C6478", "#8A6D1B", "#1F7F8C" }.Select(c =>
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c));
            brush.Freeze();
            return (Brush)brush;
        })];

    public MemberRow(TeamMember member, int index, MemberSchedule? schedule, IReadOnlyList<EventBar> bars)
    {
        Name = member.Label;
        Initial = Name.Length > 0 ? Name[..1] : "?";
        Avatar = AvatarBrushes[index % AvatarBrushes.Length];
        Bars = bars;

        if (schedule is null)
        {
            Status = "読み込み中…";
        }
        else if (schedule.Error is not null)
        {
            HasError = true;
            Status = schedule.FetchedAt is { } at ? $"取得に失敗（{at.LocalDateTime:H:mm} の予定）" : "取得に失敗";
            StatusDetail = schedule.Error;
        }
        else if (schedule.IsLimited)
        {
            Status = "空き時間のみ";
            StatusDetail = "予定表が共有されていないため、分かる範囲だけを表示しています。";
        }
    }

    public string Name { get; }
    public string Initial { get; }
    public Brush Avatar { get; }
    public bool HasError { get; }
    public string? Status { get; }
    public string? StatusDetail { get; }
    public IReadOnlyList<EventBar> Bars { get; }
}
