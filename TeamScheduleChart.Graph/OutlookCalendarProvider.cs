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
        var client = new GraphCalendarClient(http, signIn.GetTokenAsync, time.LocalTimeZone, MsalSignIn.Scopes.Contains(MsalSignIn.SearchScope));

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
            if (signedIn is not null && GraphCalendarClient.OwnsMail(signedIn, mail)) return (client, GraphCalendarClient.ToUserInfo(signedIn));
        }
        if (interactive)
        {
            await signIn.SignInAsync(mail, ct);
            signedIn = await client.GetProfileAsync(ct);
            if (GraphCalendarClient.OwnsMail(signedIn, mail)) return (client, GraphCalendarClient.ToUserInfo(signedIn));
        }
        throw new CalendarSignInRequiredException(signedIn is null
            ? "Outlook の予定を見るには、サインインしてください。"
            : $"設定したメールアドレス（{mail}）と違うアカウント（{GraphCalendarClient.ToUserInfo(signedIn).Mail}）でサインインしています。");
    }

    public string GetApprovalRequest(IReadOnlyDictionary<string, string> values)
    {
        // MSAL は openid などの 3 つを必ず一緒に求めるので、承認にも含める
        var scopes = string.Join(" ", MsalSignIn.Scopes.Select(s => "https://graph.microsoft.com/" + s)) + " openid profile offline_access";
        return $"""
            TeamScheduleChart（チームの予定表を表示する Windows アプリ）の利用に、管理者の同意をお願いします。

            クライアント ID: {values[ClientId]}
            テナント ID: {values[TenantId]}
            アクセス許可（Microsoft Graph、委任）: {string.Join("、", MsalSignIn.Scopes)}

            次の URL を管理者のアカウントで開き、承認してください。
            https://login.microsoftonline.com/{Uri.EscapeDataString(values[TenantId])}/v2.0/adminconsent?client_id={values[ClientId]}&scope={Uri.EscapeDataString(scopes)}&redirect_uri={Uri.EscapeDataString(MsalSignIn.RedirectUri)}

            承認の後に開く http://localhost のページは表示できませんが、アドレスに「admin_consent=True」があり「error」が無ければ、承認は済んでいます。
            """;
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
}
