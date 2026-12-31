# TeamScheduleChart

チーム全員の Outlook の予定を、1 枚のガントチャートで見る Windows アプリです。

- 日・週はチーム全員、月は 1 人の予定を表示します。
- 予定のない休日と、稼働時間外の時刻を省きます。
- 自分の予定は、ドラッグや編集画面で変更できます。招待への返事や削除もできます。ただし Outlook では、今のところ読み取り専用です。
- ほかのメンバーの予定は、相手の共有設定で許された範囲だけを表示します。

Outlook への接続は、疑似サーバーでの単体テストまでで、実際のテナントでは未確認です。

## 起動

Windows と [.NET 10 SDK](https://dotnet.microsoft.com/download) が必要です。

```
run.cmd
```

初めて起動したときは、架空の予定（見本データ）を表示します。

## Outlook に接続する

会社や学校の Microsoft 365 アカウントが対象です。

1. Microsoft Entra 管理センターでアプリを登録し、「モバイル アプリケーションとデスクトップ アプリケーション」のリダイレクト URI に `http://localhost` を加えます。
2. Microsoft Graph の委任されたアクセス許可に、`User.Read`、`Calendars.Read`、`Calendars.Read.Shared` を加えます。組織によっては管理者の同意が必要です。
3. アプリの設定の「接続」で、テナント ID・クライアント ID・自分のメールアドレスを入力して保存します。
   「管理者の承認が必要」と表示されたら、アプリの「管理者への依頼文をコピー」で、承認用の URL を含む文を管理者に送れます。
4. 設定の「チーム」で、メンバーをメールアドレスで追加します。名前の検索には `User.ReadBasic.All` が要るため、今のところ使えません。

入力した内容は `%APPDATA%\TeamScheduleChart\settings.json` に保存します。リポジトリには含めないでください。

## テスト

```
dotnet test TeamScheduleChart.Core.Tests
```

設計は [docs/design.md](docs/design.md) にあります。
