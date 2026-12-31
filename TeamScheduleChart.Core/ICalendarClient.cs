namespace TeamScheduleChart.Core;

public sealed record UserInfo(string UserId, string DisplayName, string Mail);

/// <summary>
/// 予定表サービスへの接続。1 メソッドが 1 要求に対応し、キャッシュ・再試行・取得方法の切り替えは
/// <see cref="ScheduleService"/> が受け持つ。
/// </summary>
public interface ICalendarClient
{
    Task<UserInfo> GetMeAsync(CancellationToken ct);

    /// <summary>名前では検索できず、メールアドレスを丸ごと指定するしかないか。</summary>
    bool FindsUsersByMailOnly => false;

    Task<IReadOnlyList<UserInfo>> SearchUsersAsync(string query, CancellationToken ct);

    /// <summary>詳細取得。読む権限が無ければ <see cref="CalendarAccessDeniedException"/>。</summary>
    Task<IReadOnlyList<ScheduleEvent>> GetDetailsAsync(string userId, DateTime startUtc, DateTime endUtc, CancellationToken ct);

    /// <summary>空き時間取得。</summary>
    Task<IReadOnlyList<ScheduleEvent>> GetFreeBusyAsync(string mail, DateTime startUtc, DateTime endUtc, CancellationToken ct);

    /// <summary>招待に応答し、主催者へ返信を送る。</summary>
    Task RespondAsync(string eventId, bool accept, string? comment, CancellationToken ct);

    /// <summary>自分の予定を変える。null の項目は送らない。</summary>
    Task UpdateAsync(string eventId, EventChanges changes, CancellationToken ct);

    /// <summary>自分が主催する会議をキャンセルし、参加者へ通知する。</summary>
    Task CancelAsync(string eventId, string? comment, CancellationToken ct);

    /// <summary>自分の予定表から削除する。</summary>
    Task DeleteAsync(string eventId, CancellationToken ct);
}

public sealed class CalendarAccessDeniedException(string message) : Exception(message);

/// <summary>要求数の制限（HTTP 429）。</summary>
public sealed class CalendarThrottledException(TimeSpan retryAfter) : Exception("要求数の制限を受けました。")
{
    public TimeSpan RetryAfter { get; } = retryAfter;
}
