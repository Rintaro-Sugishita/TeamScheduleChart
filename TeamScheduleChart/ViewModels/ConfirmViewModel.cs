using CommunityToolkit.Mvvm.ComponentModel;
using TeamScheduleChart.Core;

namespace TeamScheduleChart.ViewModels;

/// <summary>参加の応答・削除・ドラッグによる時間変更の確認画面。</summary>
public sealed partial class ConfirmViewModel : OperationViewModel
{
    private readonly Func<string?, CancellationToken, Task> _send;

    private ConfirmViewModel(EventBar bar, string heading, string description, string action, string? commentLabel,
        bool isDestructive, Func<string?, CancellationToken, Task> send)
    {
        Bar = bar;
        Heading = heading;
        Description = bar.Event.IsRecurring ? description + "\n定期的な予定のうち、この 1 回だけが対象です。" : description;
        Action = action;
        CommentLabel = commentLabel;
        IsDestructive = isDestructive;
        _send = send;
    }

    public EventBar Bar { get; }

    /// <summary>変更後の時間帯。時間を変えるときだけ出す。</summary>
    public string? NewTimeText { get; private init; }

    public string Heading { get; }
    public string Description { get; }
    public string Action { get; }
    public string? CommentLabel { get; }
    public bool HasComment => CommentLabel is not null;
    public bool IsDestructive { get; }

    [ObservableProperty] public partial string Comment { get; set; } = "";

    public override Task<bool> ExecuteAsync() =>
        SendAsync(ct => _send(string.IsNullOrWhiteSpace(Comment) ? null : Comment.Trim(), ct));

    public static ConfirmViewModel Respond(EventBar bar, bool accept, ScheduleService service) => new(bar,
        accept ? "参加を許可しますか？" : "参加を拒否しますか？",
        accept ? "主催者へ、参加の返信を送ります。" : "主催者へ不参加の返信を送り、自分の予定表から外します。",
        accept ? "許可する" : "拒否する", "主催者への返信（省略可）", !accept,
        (comment, ct) => service.RespondAsync(bar.Event, accept, comment, ct));

    public static ConfirmViewModel Move(EventBar bar, EventPeriod period, ScheduleService service) => new(bar,
        "時間を変更しますか？",
        bar.Event.Kind switch
        {
            EventKind.Organized => $"参加者 {bar.Event.Attendees.Count} 人へ、更新の通知が届きます。",
            EventKind.Invited => EventEditorViewModel.OriginalNotice(bar.Event),
            _ => "自分の予定表の時間を変えます。",
        },
        "変更する", null, false,
        (_, ct) => service.UpdateAsync(bar.Event, new EventChanges { Period = period }, ct))
    {
        NewTimeText = EventBar.Format(period),
    };

    public static ConfirmViewModel Delete(EventBar bar, ScheduleService service)
    {
        var organized = bar.Event.Kind == EventKind.Organized;
        return new(bar,
            organized ? "会議をキャンセルしますか？" : "予定を削除しますか？",
            bar.Event.Kind switch
            {
                EventKind.Organized => $"参加者 {bar.Event.Attendees.Count} 人へ、キャンセルの通知を送ります。",
                EventKind.Invited => "自分の予定表からだけ削除します。主催者へ不参加を伝えるには「参加を拒否」を使ってください。",
                _ => "自分の予定表から削除します。",
            },
            organized ? "会議をキャンセル" : "削除する", organized ? "参加者への連絡（省略可）" : null, true,
            (comment, ct) => service.DeleteAsync(bar.Event, comment, ct));
    }
}
