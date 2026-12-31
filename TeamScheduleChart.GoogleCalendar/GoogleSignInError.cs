namespace TeamScheduleChart.GoogleCalendar;

/// <summary>Google のサインインのエラーを、次にすることが分かる文にする。</summary>
public static class GoogleSignInError
{
    internal const string ScopeMissing =
        "カレンダーを見る許可がありません。サインインし直し、確認の画面で Google カレンダーの項目にチェックを入れてください。";

    public static string Describe(string? code, string? description)
    {
        var advice = code switch
        {
            "access_denied" => "許可されませんでした。",
            "invalid_client" => "クライアント ID とクライアント シークレットを確かめてください。",
            "unauthorized_client" or "redirect_uri_mismatch" => "クライアントの種類が「デスクトップ アプリ」か確かめてください。",
            _ => null,
        };
        return $"サインインできませんでした（{code}）。{advice}\n\n{description}".Trim();
    }
}
