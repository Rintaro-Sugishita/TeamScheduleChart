---
document: SD-TSC-001
title: TeamScheduleChart 設計書
version: 0.1
status: draft
author: ""
updated: 2026-12-30
theme: default
output: [html, pdf]
contents: true
---

# TeamScheduleChart 設計書

## 概要 {#sec-overview}

### 目的 {#sec-purpose}

TeamScheduleChart は、チーム全員の Outlook の予定を 1 枚のガントチャートで見るための Windows アプリである。WorkManage の拡張機能として起動し、WorkManage に登録された休日を使って、予定のない非稼働日を隠す。

### 対象範囲 {#sec-scope}

本書は @tbl-features の機能を扱う。段階の分け方は @sec-phases に示す。

@import "design/features.table" {#tbl-features caption="機能一覧"}

次のものは対象外とする。

- 新しい予定の作成
- 他人の予定の編集
- チーム登録の利用者間での共有
- 個人の Microsoft アカウント（outlook.com など）での利用。空き時間取得が対応していないため

### 用語 {#sec-terms}

@import "../shared/glossary.table" {#tbl-glossary caption="用語集"}

---

## 全体構成 {#sec-architecture}

@import "design/architecture.dgm" {#fig-architecture caption="全体構成"}

@fig-architecture のとおり、アプリを 3 つのプロジェクトに分ける。`TeamScheduleChart.Core` は画面にも Graph にも依存させず、単体テストの対象にする。

- **画面**は .NET 10 の WPF で作り、チャートには `FrostNova.TimeRangeChart.Wpf` の `GridTimeRangeChart` を使う。
- **サインイン**には MSAL を使い、利用者本人の権限だけで動かす。アプリ単独の権限とシークレットは使わない。
- **`TenantId` と `ClientId`** は設定ファイルから読む。ソースコードとリポジトリには書かない。

### WorkManage との連携 {#sec-workmanage}

WorkManage 本体は変更しない。拡張機能の YAML でメイン画面にボタンを追加し、別プロセスとして起動する。

```yaml
Name: TeamScheduleChart
Description: チームの予定表を表示する
Author: R.Sugishita
Version: 0.1.0
Items:
  - ExType: button
    Name: OpenTeamSchedule
    Screen: MainWindow
    ButtonText: 予定表
    Path: TeamScheduleChart.exe
    NeedWait: false
```

非稼働日は、`WorkManage.Contracts` の `SettingClass.DataPath` の下にある `holidays` フォルダの全ファイルから読む。1 行に 1 日付が書かれており、日付として読めない行は無視する。

読み取りは `INonWorkingDayProvider` の裏に置く。WorkManage の保存形式が変わったときや、起動時の引数で受け取る方式に変えるときに、ここだけを差し替えるためである。フォルダが無いときは非稼働日なしとして動かし、その旨を画面に表示する。

---

## 画面 {#sec-screen}

### メイン画面 {#sec-main}

@import "design/main-screen.dgm" {#fig-main caption="メイン画面（日表示）"}

1 行を 1 人とし、@fig-main のように選択中のチームのメンバーを登録した表示順で並べる。同じ人の予定が重なるときは、行の中で段に分ける。

- **日表示**は 1 日、**週表示**は月曜からの 7 日を横軸にする。
- **レンジ**には予定のタイトルを表示する。
- **ツールチップ**にはタイトル、時間帯、参加者、内容を表示する。取得できなかった項目は出さない。
- **非公開の予定**は、自分のものを除き「非公開の予定」とだけ表示する。

### 月表示 {#sec-month}

月表示は個人だけを対象とし、**1 行を 1 日、横軸を時刻**とする。1 か月を横に並べると 1 時間の予定が数ピクセルになり、タイトルを読めないためである。日をまたぐ予定は、日ごとに分けて表示する。

### 非稼働日の非表示 {#sec-hide}

非稼働日のうち、**表示中のメンバーの誰にも予定がない日**を隠す。複数日にわたる予定は、かかるすべての日に予定があるとみなす。

週表示には課題がある。`GridTimeRangeChart` の時間軸は開始から終了まで均等で、`NonWorkingTimes` は背景を塗るだけのため、途中の日を詰められない。

そこで、`FrostNova.TimeRangeChart.Wpf` に**指定した時間帯を軸から除く機能**を追加する。位置と時刻の変換は `TimeToPoint` と `PointToTime` に集まっているので、変更の中心はここになる。目盛りの描画とドラッグ時の移動量も合わせて直す。同じ機能で夜間も隠せるため、週表示のレンジを広く取れる。

この機能ができるまでは、非稼働日を背景色で示す。日表示では、前後の移動で非表示の日を飛ばす。月表示では行を出さないだけでよい。

### チーム設定 {#sec-team}

チームの追加・名前変更・削除と、メンバーの追加・削除・表示名・並べ替えを行う。メンバーは組織内のユーザーを検索して追加する。設定は @tbl-data の内容で各自の PC に保存する。

@import "design/data.table" {#tbl-data caption="保存する設定"}

---

## 予定の取得 {#sec-fetch}

@import "design/fetch-flow.dgm" {#fig-fetch caption="メンバー 1 人分の予定の取得"}

ほかのメンバーの予定をどこまで見られるかは、相手の予定表の共有設定で決まる。まず詳細取得を試し、読めなければ空き時間取得に切り替える（@fig-fetch）。空き時間取得では参加者と内容は分からず、タイトルも相手の設定によっては分からない。その場合は「予定あり」と表示する。

- 定期的な予定は、`calendarView` が展開した 1 回ごとの予定として扱う。
- 時刻は UTC で受け取り、PC のタイムゾーンで表示する。終日の予定は日付のまま扱い、変換しない。
- 取得は表示中の期間だけとし、結果はメモリにだけ持つ。予定の内容をディスクに保存しない。
- 1 人の取得に失敗しても、ほかの人の予定は表示する。失敗した行にはその旨を出す。
- 要求数の制限（HTTP 429）を受けたら、`Retry-After` の時間だけ待って再試行する。

### 権限 {#sec-permissions}

@import "design/permissions.table" {#tbl-permissions caption="Graph のアクセス許可（委任）"}

段階 1 は読み取り権限だけで動く（@tbl-permissions）。管理者の同意が要るかどうかは、導入先のテナントの設定による。

---

## 予定の操作 {#sec-operations}

右クリックメニューには、@tbl-operations でその予定に許された操作だけを出す。

@import "design/operations.table" {#tbl-operations caption="予定の種類と操作"}

招待された予定を編集できないのは、変更が自分の予定表にしか反映されず、ほかの参加者とずれるためである。

- **参加許可/拒否**は主催者へ返信を送る。
- **編集**は詳細編集画面で行い、変更した項目だけを送る。
- **内容の編集**では、オンライン会議の参加情報を消さない。オンライン会議の予定は、本文の編集を不可とする。
- **削除**は、予定の種類に応じた説明を確認画面に出してから行う。

### ドラッグによる時間変更 {#sec-drag}

@import "design/drag-flow.dgm" {#fig-drag caption="ドラッグによる時間変更"}

参加者がいる予定の時間を変えると、参加者に更新の通知が届く。誤操作で通知を送らないよう、ドロップ後に変更前後の時間を示して確認する（@fig-drag）。更新に失敗したときは、エラーを表示して元の位置に戻す。移動は 15 分単位とし、別の人の行へは動かせない。

---

## 開発段階 {#sec-phases}

@import "design/phases.table" {#tbl-phases caption="開発段階"}

段階 1 だけで日々の確認に使えるようにし、書き込み権限が要る機能は後に回す。

## 未決事項 {#sec-issues}

@import "design/issues.table" {#tbl-issues caption="未決事項"}

---

@import "design/revision.md"
