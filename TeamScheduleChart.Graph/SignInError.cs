using System.Text.RegularExpressions;
using Microsoft.Identity.Client;

namespace TeamScheduleChart.Graph;

/// <summary>Microsoft Entra ID のエラーを、番号と次にすることが分かる文にする。</summary>
public static partial class SignInError
{
    public static string Describe(MsalException ex)
    {
        var code = CodePattern().Match(ex.Message) is { Success: true } match ? match.Value : ex.ErrorCode;
        var advice = code switch
        {
            "AADSTS90094" or "AADSTS90093" or "consent_required" =>
                "管理者の承認が必要です。管理者にアプリの承認を依頼するか、設定の「接続」で使わない機能を外してください。",
            "AADSTS65001" or "AADSTS65004" or "access_denied" =>
                "アクセス許可への同意が得られていません。自分で同意できないときは、管理者に承認を依頼してください。",
            "AADSTS50011" or "AADSTS500113" => "アプリの登録に、リダイレクト URI「http://localhost」（モバイルとデスクトップ）を加えてください。",
            "AADSTS700016" => "このテナントにアプリが見つかりません。クライアント ID とテナント ID を確かめてください。",
            "AADSTS90002" => "テナントが見つかりません。テナント ID を確かめてください。",
            "AADSTS50020" => "このアカウントはテナントに登録されていません。メールアドレスとテナント ID を確かめてください。",
            "unauthorized_client" => "アプリの登録の「サポートされているアカウントの種類」に、サインインするアカウントの種類が含まれているか確かめてください。",
            "AADSTS50105" => "アプリの利用者に割り当てられていません。管理者に割り当てを依頼してください。",
            "AADSTS53003" => "組織のアクセス制限（条件付きアクセス）で止められました。管理者に確認してください。",
            "AADSTS7000218" => "アプリの登録の認証の設定で「パブリック クライアント フローを許可する」を有効にし、リダイレクト URI を「モバイルとデスクトップ」に登録してください。",
            _ => null,
        };
        return $"サインインできませんでした（{code}）。{advice}\n\n{ex.Message.Trim()}";
    }

    [GeneratedRegex(@"AADSTS\d+")]
    private static partial Regex CodePattern();
}
