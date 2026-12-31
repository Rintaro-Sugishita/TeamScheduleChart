using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Extensions.Msal;
using TeamScheduleChart.Core;

namespace TeamScheduleChart.Graph;

/// <summary>Microsoft Entra ID へのサインイン。</summary>
public interface IGraphSignIn
{
    /// <summary>前回のサインインを引き継ぐ。引き継げなければ false。</summary>
    Task<bool> TrySilentAsync(string mail, CancellationToken ct);

    /// <summary>ブラウザーを開いてサインインさせる。</summary>
    Task SignInAsync(CancellationToken ct);

    Task<string> GetTokenAsync(CancellationToken ct);

    Task SignOutAsync();
}

/// <summary>MSAL によるサインイン。トークンは、Windows の利用者ごとの鍵で暗号化して保存する。</summary>
public sealed class MsalSignIn : IGraphSignIn
{
    internal const string RedirectUri = "http://localhost";

    private const string CompletedPage =
        "<html><head><meta charset='utf-8'><title>TeamScheduleChart</title></head>"
        + "<body style='font-family:sans-serif;margin:3em'>{0}この画面を閉じて、TeamScheduleChart に戻ってください。</body></html>";

    private readonly IPublicClientApplication _app;
    private readonly IReadOnlyList<string> _scopes;
    private readonly Lazy<Task> _cache;
    private IAccount? _account;

    public MsalSignIn(string tenantId, string clientId, IReadOnlyList<string> scopes, string cacheDirectory)
    {
        _scopes = scopes;
        _app = PublicClientApplicationBuilder.Create(clientId)
            .WithAuthority(AzureCloudInstance.AzurePublic, tenantId)
            .WithRedirectUri(RedirectUri)
            .Build();
        _cache = new Lazy<Task>(async () =>
        {
            var storage = new StorageCreationPropertiesBuilder("signin.cache", cacheDirectory).Build();
            (await MsalCacheHelper.CreateAsync(storage)).RegisterCache(_app.UserTokenCache);
        });
    }

    public async Task<bool> TrySilentAsync(string mail, CancellationToken ct)
    {
        await _cache.Value;
        var accounts = (await _app.GetAccountsAsync()).ToList();
        // メールアドレスとサインイン名が違う組織もあるので、一致しなければ残っているアカウントを試す
        _account = accounts.Find(a => mail.Equals(a.Username, StringComparison.OrdinalIgnoreCase)) ?? accounts.FirstOrDefault();
        if (_account is null) return false;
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
        await _cache.Value;
        try
        {
            // メールアドレスとサインイン名が違う組織もあるので、アカウントは決め打ちせず画面で選ばせる
            var result = await _app.AcquireTokenInteractive(_scopes)
                .WithUseEmbeddedWebView(false)
                .WithSystemWebViewOptions(new SystemWebViewOptions
                {
                    HtmlMessageSuccess = string.Format(CompletedPage, "サインインしました。"),
                    HtmlMessageError = string.Format(CompletedPage, "サインインできませんでした。"),
                })
                .ExecuteAsync(ct);
            _account = result.Account;
        }
        catch (MsalClientException ex) when (ex.ErrorCode == MsalError.AuthenticationCanceledError && !ct.IsCancellationRequested)
        {
            throw new CalendarSignInRequiredException("サインインが取り消されました。");
        }
        catch (MsalException ex) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException(SignInError.Describe(ex), ex);
        }
        catch (MsalException)
        {
            throw new OperationCanceledException(ct);
        }

        foreach (var other in await _app.GetAccountsAsync())
        {
            if (other.HomeAccountId?.Identifier != _account.HomeAccountId?.Identifier) await _app.RemoveAsync(other);
        }
    }

    public async Task<string> GetTokenAsync(CancellationToken ct)
    {
        if (_account is null) throw new CalendarSignInRequiredException("サインインしていません。");
        try
        {
            return (await _app.AcquireTokenSilent(_scopes, _account).ExecuteAsync(ct)).AccessToken;
        }
        catch (MsalUiRequiredException ex)
        {
            throw new CalendarSignInRequiredException(SignInError.Describe(ex));
        }
        catch (MsalException ex)
        {
            throw new InvalidOperationException(SignInError.Describe(ex), ex);
        }
    }

    public async Task SignOutAsync()
    {
        await _cache.Value;
        _account = null;
        foreach (var account in await _app.GetAccountsAsync()) await _app.RemoveAsync(account);
    }
}
