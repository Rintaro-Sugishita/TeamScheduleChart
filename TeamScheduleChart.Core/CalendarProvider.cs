namespace TeamScheduleChart.Core;

/// <summary>
/// 予定表の種類（Outlook など）。種類を増やすときは、これと <see cref="ICalendarClient"/> を実装して
/// アプリの一覧に加える。設定画面の入力欄は <see cref="Fields"/> から作る。
/// </summary>
public interface ICalendarProvider
{
    /// <summary>設定ファイルに書く識別子。後から変えない。</summary>
    string Id { get; }

    string Name { get; }

    /// <summary>設定画面に出す説明。</summary>
    string Description { get; }

    /// <summary>架空の予定を返すか。</summary>
    bool IsSample { get; }

    /// <summary>予定の追加・変更・応答・削除をさせないか。</summary>
    bool IsReadOnly(IReadOnlyDictionary<string, string> values);

    /// <summary>サインインして使うか。</summary>
    bool HasSignIn => true;

    /// <summary>接続に要る設定項目。</summary>
    IReadOnlyList<ConnectionField> Fields { get; }

    /// <summary>設定の誤りを説明する文。問題が無ければ null。</summary>
    string? Validate(IReadOnlyDictionary<string, string> values);

    /// <summary>
    /// 接続して本人を確かめる。利用者の操作が要るのに interactive が false なら
    /// <see cref="CalendarSignInRequiredException"/>。
    /// </summary>
    Task<(ICalendarClient Client, UserInfo Me)> ConnectAsync(
        IReadOnlyDictionary<string, string> values, bool interactive, CancellationToken ct);

    /// <summary>組織の管理者に接続の承認を頼む文。承認の仕組みが無ければ null。</summary>
    string? GetApprovalRequest(IReadOnlyDictionary<string, string> values) => null;

    /// <summary>保存してあるサインインの情報を消す。</summary>
    Task SignOutAsync(IReadOnlyDictionary<string, string> values);
}

/// <param name="IsSwitch">する・しないの選択か。値は、するなら <see cref="On"/>、しないなら空。</param>
public sealed record ConnectionField(string Key, string Label, string Hint, bool IsSwitch = false)
{
    public const string On = "true";
}

/// <summary>サインインし直さないと続けられない。</summary>
public sealed class CalendarSignInRequiredException(string message) : Exception(message);

public enum ConnectionState
{
    Connected,

    /// <summary>設定が足りないか、誤っている。</summary>
    NotConfigured,
    SignInRequired,
    Failed,
}

/// <summary>接続の結果。接続できなかったときの Client は、どの要求にも Problem を返す。</summary>
public sealed record CalendarConnection(
    ICalendarProvider Provider, ICalendarClient Client, UserInfo Me, ConnectionState State, string? Problem)
{
    public bool IsReadOnly { get; init; }

    public static CalendarConnection Disconnected(ICalendarProvider provider, ConnectionState state, string problem) =>
        new(provider, new DisconnectedClient(problem), new UserInfo("", "自分", ""), state, problem);

    private sealed class DisconnectedClient(string problem) : ICalendarClient
    {
        private CalendarSignInRequiredException Error => new(problem);

        public Task<UserInfo> GetMeAsync(CancellationToken ct) => throw Error;
        public Task<IReadOnlyList<UserInfo>> SearchUsersAsync(string query, CancellationToken ct) => throw Error;
        public Task<IReadOnlyList<ScheduleEvent>> GetDetailsAsync(string userId, DateTime startUtc, DateTime endUtc, CancellationToken ct) => throw Error;
        public Task<IReadOnlyList<ScheduleEvent>> GetFreeBusyAsync(string mail, DateTime startUtc, DateTime endUtc, CancellationToken ct) => throw Error;
        public Task RespondAsync(string eventId, bool accept, string? comment, CancellationToken ct) => throw Error;
        public Task CreateAsync(EventDraft draft, string requestId, CancellationToken ct) => throw Error;
        public Task UpdateAsync(ScheduleEvent e, EventChanges changes, CancellationToken ct) => throw Error;
        public Task CancelAsync(string eventId, string? comment, CancellationToken ct) => throw Error;
        public Task DeleteAsync(string eventId, CancellationToken ct) => throw Error;
    }
}

/// <summary>設定で選ばれた種類の予定表に接続する。</summary>
public sealed class CalendarConnector(IReadOnlyList<ICalendarProvider> providers, AppSettings settings)
{
    public IReadOnlyList<ICalendarProvider> Providers { get; } = providers;

    public ICalendarProvider Current => Providers.FirstOrDefault(p => p.Id == settings.Provider) ?? Providers[0];

    /// <summary>管理者に接続の承認を頼む文。設定が足りないか、承認が要らない種類なら null。</summary>
    public string? ApprovalRequest =>
        settings.ConnectionOf(Current.Id) is var values && Current.Validate(values) is null ? Current.GetApprovalRequest(values) : null;

    /// <summary>接続する。中止のほかは例外にせず、結果の Problem に入れる。</summary>
    public async Task<CalendarConnection> ConnectAsync(bool interactive, CancellationToken ct)
    {
        var provider = Current;
        var values = settings.ConnectionOf(provider.Id);
        if (provider.Validate(values) is { } invalid)
        {
            return CalendarConnection.Disconnected(provider, ConnectionState.NotConfigured, invalid);
        }
        try
        {
            var (client, me) = await provider.ConnectAsync(values, interactive, ct);
            return new CalendarConnection(provider, client, me, ConnectionState.Connected, null) { IsReadOnly = provider.IsReadOnly(values) };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (CalendarSignInRequiredException ex)
        {
            return CalendarConnection.Disconnected(provider, ConnectionState.SignInRequired, ex.Message);
        }
        catch (Exception ex)
        {
            return CalendarConnection.Disconnected(provider, ConnectionState.Failed, ex.Message);
        }
    }
}
