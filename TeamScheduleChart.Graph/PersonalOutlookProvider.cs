using TeamScheduleChart.Core;

namespace TeamScheduleChart.Graph;

/// <summary>個人の Microsoft アカウント（outlook.com など）の予定表。</summary>
/// <param name="createSignIn">クライアント ID と要求するアクセス許可から、サインインの処理を作る。</param>
public sealed class PersonalOutlookProvider(
    HttpClient http, Func<string, IReadOnlyList<string>, IGraphSignIn> createSignIn, TimeProvider time) : ICalendarProvider
{
    public const string ClientId = "ClientId";
    public const string CanEdit = "CanEdit";

    private (string ClientId, bool CanEdit, IGraphSignIn SignIn)? _signIn;

    public string Id => "outlook-personal";
    public string Name => "Outlook（個人用）";
    public string Description =>
        "outlook.com などの個人の Microsoft アカウントでサインインして接続します。自分の一覧にある予定表を並べられます。"
        + "\nMicrosoft Entra 管理センターでアプリを登録し、アカウントの種類に個人の Microsoft アカウントを含め、"
        + "「モバイル アプリケーションとデスクトップ アプリケーション」のリダイレクト URI「http://localhost」を加えてください。"
        + "\nアプリを登録できないときは、予定表を ICS 形式で公開し、「iCalendar」で接続すれば見られます。";
    public bool IsSample => false;
    public bool IsReadOnly(IReadOnlyDictionary<string, string> values) => !IsEditable(values);

    private static bool IsEditable(IReadOnlyDictionary<string, string> values) => values.GetValueOrDefault(CanEdit) == ConnectionField.On;

    public IReadOnlyList<ConnectionField> Fields { get; } =
    [
        new(ClientId, "クライアント ID", "アプリの登録の「アプリケーション (クライアント) ID」"),
        new(CanEdit, "予定を追加・変更する", "招待への返事と削除、ドラッグでの変更もできるようになります。変えられるのは、自分の既定の予定表だけです", IsSwitch: true),
    ];

    public string? Validate(IReadOnlyDictionary<string, string> values) =>
        Guid.TryParse(values.GetValueOrDefault(ClientId), out _) ? null : "クライアント ID を 00000000-0000-0000-0000-000000000000 の形で入力してください。";

    public async Task<(ICalendarClient Client, UserInfo Me)> ConnectAsync(
        IReadOnlyDictionary<string, string> values, bool interactive, CancellationToken ct)
    {
        var signIn = GetSignIn(values);
        var client = new GraphCalendarClient(http, signIn.GetTokenAsync, time.LocalTimeZone, canSearch: false, isPersonal: true);
        // サインインし直すと前のアカウントは消えるので、残っているのは 1 つだけ
        if (await signIn.TrySilentAsync("", ct))
        {
            try
            {
                return (client, await client.GetMeAsync(ct));
            }
            catch (CalendarSignInRequiredException) when (interactive)
            {
            }
        }
        if (!interactive) throw new CalendarSignInRequiredException("Outlook の予定を見るには、サインインしてください。");
        await signIn.SignInAsync(ct);
        return (client, await client.GetMeAsync(ct));
    }

    public Task SignOutAsync(IReadOnlyDictionary<string, string> values) =>
        Validate(values) is null ? GetSignIn(values).SignOutAsync() : Task.CompletedTask;

    private IGraphSignIn GetSignIn(IReadOnlyDictionary<string, string> values)
    {
        var (id, canEdit) = (values[ClientId], IsEditable(values));
        if (_signIn is not { } current || current.ClientId != id || current.CanEdit != canEdit)
        {
            _signIn = current = (id, canEdit, createSignIn(id,
                ["User.Read", canEdit ? "Calendars.ReadWrite" : "Calendars.Read", "Calendars.Read.Shared"]));
        }
        return current.SignIn;
    }
}
