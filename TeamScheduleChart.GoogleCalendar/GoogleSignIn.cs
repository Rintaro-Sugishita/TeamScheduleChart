using System.Runtime.Versioning;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using TeamScheduleChart.Core;

namespace TeamScheduleChart.GoogleCalendar;

/// <summary>Google アカウントへのサインイン。</summary>
public interface IGoogleSignIn
{
    /// <summary>前回のサインインを引き継ぐ。引き継げなければ false。</summary>
    Task<bool> TrySilentAsync(CancellationToken ct);

    /// <summary>ブラウザーを開いてサインインさせる。</summary>
    Task SignInAsync(CancellationToken ct);

    Task<string> GetTokenAsync(CancellationToken ct);

    Task SignOutAsync();
}

/// <summary>Google の公式ライブラリによるサインイン。</summary>
[SupportedOSPlatform("windows")]
public sealed class GoogleSignIn : IGoogleSignIn
{
    /// <summary>予定を見るだけの権限。</summary>
    internal const string Scope = "https://www.googleapis.com/auth/calendar.readonly";

    private const string CompletedPage =
        "<html><head><meta charset='utf-8'><title>TeamScheduleChart</title></head>"
        + "<body style='font-family:sans-serif;margin:3em'>この画面を閉じて、TeamScheduleChart に戻ってください。</body></html>";

    private readonly string _user;
    private readonly PkceGoogleAuthorizationCodeFlow _flow;
    private UserCredential? _credential;

    public GoogleSignIn(string clientId, string clientSecret, string cacheDirectory)
    {
        _user = clientId;
        _flow = new PkceGoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
        {
            ClientSecrets = new ClientSecrets { ClientId = clientId, ClientSecret = clientSecret },
            Scopes = [Scope],
            // 前回と違うアカウントも選べるようにする
            Prompt = "select_account",
            DataStore = new ProtectedDataStore(Path.Combine(cacheDirectory, "google.cache")),
        });
    }

    public async Task<bool> TrySilentAsync(CancellationToken ct)
    {
        if (await _flow.LoadTokenAsync(_user, ct) is not { RefreshToken: not null } token) return false;
        _credential = new UserCredential(_flow, _user, token);
        try
        {
            await GetTokenAsync(ct);
            return true;
        }
        catch (CalendarSignInRequiredException)
        {
            return false;
        }
    }

    public async Task SignInAsync(CancellationToken ct)
    {
        // 残っているトークンがあると、ブラウザーを開かずにそれを使ってしまう
        await _flow.DeleteTokenAsync(_user, ct);
        try
        {
            var credential = await new AuthorizationCodeInstalledApp(_flow, new LocalServerCodeReceiver(CompletedPage)).AuthorizeAsync(_user, ct);
            // 確認の画面では、権限ごとにチェックを外せる
            if (credential.Token.Scope?.Split(' ').Contains(Scope) == false)
            {
                await _flow.DeleteTokenAsync(_user, ct);
                throw new CalendarSignInRequiredException(GoogleSignInError.ScopeMissing);
            }
            _credential = credential;
        }
        catch (TokenResponseException ex)
        {
            throw new InvalidOperationException(GoogleSignInError.Describe(ex.Error?.Error, ex.Error?.ErrorDescription), ex);
        }
    }

    public async Task<string> GetTokenAsync(CancellationToken ct)
    {
        if (_credential is null) throw new CalendarSignInRequiredException("サインインしていません。");
        try
        {
            return await _credential.GetAccessTokenForRequestAsync(cancellationToken: ct);
        }
        catch (TokenResponseException ex) when (ex.Error?.Error == "invalid_grant")
        {
            throw new CalendarSignInRequiredException("サインインの有効期限が切れました。もう一度サインインしてください。");
        }
        catch (TokenResponseException ex)
        {
            throw new InvalidOperationException(GoogleSignInError.Describe(ex.Error?.Error, ex.Error?.ErrorDescription), ex);
        }
    }

    public async Task SignOutAsync()
    {
        var token = await _flow.LoadTokenAsync(_user, CancellationToken.None);
        _credential = null;
        // この PC の情報を先に消し、Google への取り消しは通信できなくても続ける
        await _flow.DeleteTokenAsync(_user, CancellationToken.None);
        if (token?.RefreshToken is not { } refreshToken) return;
        try
        {
            await _flow.RevokeTokenAsync(_user, refreshToken, CancellationToken.None);
        }
        catch (Exception ex) when (ex is TokenResponseException or HttpRequestException or OperationCanceledException)
        {
        }
    }
}
