using TeamScheduleChart.Core;

namespace TeamScheduleChart.GoogleCalendar;

/// <summary>Google カレンダー。予定を見るだけで、変更はできない。</summary>
/// <param name="createSignIn">クライアント ID とシークレットから、サインインの処理を作る。</param>
public sealed class GoogleCalendarProvider(HttpClient http, Func<string, string, IGoogleSignIn> createSignIn) : ICalendarProvider
{
    public const string ClientId = "ClientId";
    public const string ClientSecret = "ClientSecret";

    private (string Id, string Secret, IGoogleSignIn SignIn)? _signIn;

    public string Id => "google";
    public string Name => "Google カレンダー";
    public string Description =>
        "Google アカウントでサインインして、予定を表示します。見るだけで、変更はできません。"
        + "\nGoogle Cloud でプロジェクトを作って Google Calendar API を有効にし、「デスクトップ アプリ」の OAuth クライアントを作ってください。"
        + "自分だけで使うなら、対象を「個人用（Personal）」にすると、期限切れや警告なしで使えます。";
    public bool IsSample => false;
    public bool IsReadOnly(IReadOnlyDictionary<string, string> values) => true;

    public IReadOnlyList<ConnectionField> Fields { get; } =
    [
        new(ClientId, "クライアント ID", "「.apps.googleusercontent.com」で終わる文字列"),
        new(ClientSecret, "クライアント シークレット", "クライアント ID と一緒に発行される文字列。この PC の設定ファイルに保存します"),
    ];

    public string? Validate(IReadOnlyDictionary<string, string> values) =>
        values.GetValueOrDefault(ClientId)?.EndsWith(".apps.googleusercontent.com", StringComparison.Ordinal) != true
            ? "クライアント ID を「….apps.googleusercontent.com」の形で入力してください。"
        : string.IsNullOrWhiteSpace(values.GetValueOrDefault(ClientSecret)) ? "クライアント シークレットを入力してください。"
        : null;

    public async Task<(ICalendarClient Client, UserInfo Me)> ConnectAsync(
        IReadOnlyDictionary<string, string> values, bool interactive, CancellationToken ct)
    {
        var signIn = GetSignIn(values);
        var client = new GoogleCalendarClient(http, signIn.GetTokenAsync);
        if (await signIn.TrySilentAsync(ct))
        {
            try
            {
                return (client, await client.GetMeAsync(ct));
            }
            catch (CalendarSignInRequiredException) when (interactive)
            {
            }
        }
        if (!interactive) throw new CalendarSignInRequiredException("Google カレンダーの予定を見るには、サインインしてください。");
        await signIn.SignInAsync(ct);
        return (client, await client.GetMeAsync(ct));
    }

    public Task SignOutAsync(IReadOnlyDictionary<string, string> values) =>
        Validate(values) is null ? GetSignIn(values).SignOutAsync() : Task.CompletedTask;

    private IGoogleSignIn GetSignIn(IReadOnlyDictionary<string, string> values)
    {
        var (id, secret) = (values[ClientId], values[ClientSecret]);
        if (_signIn is not { } current || current.Id != id || current.Secret != secret)
        {
            _signIn = current = (id, secret, createSignIn(id, secret));
        }
        return current.SignIn;
    }
}
