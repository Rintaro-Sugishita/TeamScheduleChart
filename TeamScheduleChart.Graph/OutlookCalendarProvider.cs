using TeamScheduleChart.Core;

namespace TeamScheduleChart.Graph;

/// <summary>Outlook（Microsoft 365）の予定表。</summary>
/// <param name="createSignIn">テナント ID とクライアント ID から、サインインの処理を作る。</param>
public sealed class OutlookCalendarProvider(
    HttpClient http, Func<string, string, IGraphSignIn> createSignIn, TimeProvider time) : ICalendarProvider
{
    public const string TenantId = "TenantId";
    public const string ClientId = "ClientId";
    public const string Mail = "Mail";

    private (string Tenant, string Client, IGraphSignIn SignIn)? _signIn;

    public string Id => "outlook";
    public string Name => "Outlook（Microsoft 365）";
    public string Description =>
        "会社や学校の Microsoft 365 の予定表に、自分のアカウントでサインインして接続します。"
        + "Microsoft Entra 管理センターでアプリを登録し、認証に「モバイル アプリケーションとデスクトップ アプリケーション」のリダイレクト URI「http://localhost」を加えてください。"
        + "\n必要なアクセス許可（委任）: " + string.Join("、", MsalSignIn.Scopes)
        + (IsReadOnly ? "\n今は読み取り専用です。予定の変更・返事・削除はできません。" : "");
    public bool IsSample => false;
    public bool IsReadOnly => !MsalSignIn.Scopes.Contains(MsalSignIn.WriteScope);

    public IReadOnlyList<ConnectionField> Fields { get; } =
    [
        new(TenantId, "テナント ID", "アプリの登録の「ディレクトリ (テナント) ID」"),
        new(ClientId, "クライアント ID", "アプリの登録の「アプリケーション (クライアント) ID」"),
        new(Mail, "自分のメールアドレス", "サインインするアカウント。違うアカウントでは接続しません"),
    ];

    public string? Validate(IReadOnlyDictionary<string, string> values) =>
        // 組織のドメイン名でも指定できる
        !Guid.TryParse(values.GetValueOrDefault(TenantId), out _) && Uri.CheckHostName(values.GetValueOrDefault(TenantId)) != UriHostNameType.Dns
            ? "テナント ID を入力してください。"
        : !Guid.TryParse(values.GetValueOrDefault(ClientId), out _) ? "クライアント ID を 00000000-0000-0000-0000-000000000000 の形で入力してください。"
        : values.GetValueOrDefault(Mail)?.Split('@') is not [{ Length: > 0 }, { Length: > 0 }] ? "自分のメールアドレスを入力してください。"
        : null;

    public async Task<(ICalendarClient Client, UserInfo Me)> ConnectAsync(
        IReadOnlyDictionary<string, string> values, bool interactive, CancellationToken ct)
    {
        var signIn = GetSignIn(values);
        var mail = values[Mail];
        var client = new GraphCalendarClient(http, signIn.GetTokenAsync, time.LocalTimeZone);

        GraphUser? signedIn = null;
        if (await signIn.TrySilentAsync(mail, ct))
        {
            try
            {
                signedIn = await client.GetProfileAsync(ct);
            }
            catch (CalendarSignInRequiredException) when (interactive)
            {
            }
            if (signedIn is not null && IsOwner(signedIn, mail)) return (client, GraphCalendarClient.ToUserInfo(signedIn));
        }
        if (interactive)
        {
            await signIn.SignInAsync(mail, ct);
            signedIn = await client.GetProfileAsync(ct);
            if (IsOwner(signedIn, mail)) return (client, GraphCalendarClient.ToUserInfo(signedIn));
        }
        throw new CalendarSignInRequiredException(signedIn is null
            ? "Outlook の予定を見るには、サインインしてください。"
            : $"設定したメールアドレス（{mail}）と違うアカウント（{GraphCalendarClient.ToUserInfo(signedIn).Mail}）でサインインしています。");
    }

    public Task SignOutAsync(IReadOnlyDictionary<string, string> values) =>
        Validate(values) is null ? GetSignIn(values).SignOutAsync() : Task.CompletedTask;

    private IGraphSignIn GetSignIn(IReadOnlyDictionary<string, string> values)
    {
        var (tenant, client) = (values[TenantId], values[ClientId]);
        if (_signIn is not { } current || current.Tenant != tenant || current.Client != client)
        {
            _signIn = current = (tenant, client, createSignIn(tenant, client));
        }
        return current.SignIn;
    }

    private static bool IsOwner(GraphUser user, string mail) =>
        mail.Equals(user.Mail, StringComparison.OrdinalIgnoreCase)
        || mail.Equals(user.UserPrincipalName, StringComparison.OrdinalIgnoreCase);
}
