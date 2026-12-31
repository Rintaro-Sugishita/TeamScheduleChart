namespace TeamScheduleChart.Core;

/// <param name="Mail">人ではない予定表などで、分からなければ空。</param>
public sealed record UserInfo(string UserId, string DisplayName, string Mail)
{
    /// <summary>名前と、分かればメールアドレス。</summary>
    public string Label => Mail.Length > 0 ? $"{DisplayName}（{Mail}）" : DisplayName;
}

/// <summary>人や予定表を探すときに入力するもの。</summary>
public enum UserLookup
{
    NameOrMail,

    /// <summary>名前では検索できず、メールアドレスを丸ごと指定する。</summary>
    Mail,

    /// <summary>自分の一覧にある予定表の名前。</summary>
    CalendarName,

    /// <summary>予定表の URL。</summary>
    Url,
}

/// <summary>
/// 予定表サービスへの接続。1 メソッドが 1 要求に対応し、キャッシュ・再試行・取得方法の切り替えは
/// <see cref="ScheduleService"/> が受け持つ。
/// </summary>
public interface ICalendarClient
{
    Task<UserInfo> GetMeAsync(CancellationToken ct);

    UserLookup UserLookup => UserLookup.NameOrMail;

    /// <summary>予定に招待する人を探す。</summary>
    Task<IReadOnlyList<UserInfo>> SearchUsersAsync(string query, CancellationToken ct);

    UserLookup CalendarLookup => UserLookup;

    /// <summary>チームに並べる予定表を探す。人と予定表が 1 対 1 なら、人を探すのと同じ。</summary>
    Task<IReadOnlyList<UserInfo>> SearchCalendarsAsync(string query, CancellationToken ct) => SearchUsersAsync(query, ct);

    /// <summary>詳細取得。読む権限が無ければ <see cref="CalendarAccessDeniedException"/>。</summary>
    Task<IReadOnlyList<ScheduleEvent>> GetDetailsAsync(string userId, DateTime startUtc, DateTime endUtc, CancellationToken ct);

    /// <summary>空き時間取得。</summary>
    Task<IReadOnlyList<ScheduleEvent>> GetFreeBusyAsync(string mail, DateTime startUtc, DateTime endUtc, CancellationToken ct);

    /// <summary>招待に応答し、主催者へ返信を送る。</summary>
    Task RespondAsync(string eventId, bool accept, string? comment, CancellationToken ct);

    /// <summary>
    /// 自分が招待された予定のうち、主催者の予定表で変える権限があるものについて、元の予定を探す。
    /// 戻り値のキーは、渡した予定の ID。権限を調べる仕組みが無ければ空を返す。
    /// </summary>
    Task<IReadOnlyDictionary<string, EventOrigin>> FindOriginalsAsync(IReadOnlyList<ScheduleEvent> invited, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<string, EventOrigin>>(new Dictionary<string, EventOrigin>());

    /// <summary>自分の予定表に予定を加え、参加者がいれば招待を送る。</summary>
    /// <param name="requestId">送り直しても予定が二重にならないよう、同じ内容の要求に付ける同じ番号。</param>
    Task CreateAsync(EventDraft draft, string requestId, CancellationToken ct);

    /// <summary>予定を変える。null の項目は送らない。Original がある予定では、そちらを変える。</summary>
    Task UpdateAsync(ScheduleEvent e, EventChanges changes, CancellationToken ct);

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
