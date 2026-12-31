using TeamScheduleChart.Core;

namespace TeamScheduleChart.Ics;

/// <summary>.ics の URL で公開されている予定表。見るだけで、変更はできない。</summary>
/// <param name="zone">タイムゾーンの書かれていない時刻に使うタイムゾーン。</param>
public sealed class IcsCalendarProvider(HttpClient http, TimeZoneInfo zone) : ICalendarProvider
{
    public const string Url = "Url";

    public string Id => "icalendar";
    public string Name => "iCalendar（.ics の URL）";
    public string Description =>
        "多くの予定表サービスが発行する「iCal」「ICS」形式の URL から、予定を読みます。サインインは要りません。見るだけで、変更はできません。"
        + "\nほかの予定表は、設定の「チーム」で URL を入力して並べます。"
        + "\n非公開の URL は、知っている人なら誰でも予定を読めます。人に見せないでください。";
    public bool IsSample => false;
    public bool HasSignIn => false;
    public bool IsReadOnly(IReadOnlyDictionary<string, string> values) => true;

    public IReadOnlyList<ConnectionField> Fields { get; } =
    [
        new(Url, "自分の予定表の URL", "「https://」か「webcal://」で始まる URL。この PC の設定ファイルに保存します"),
    ];

    public string? Validate(IReadOnlyDictionary<string, string> values) =>
        IcsCalendarClient.Normalize(values.GetValueOrDefault(Url)) is null ? "予定表の URL を「https://」か「webcal://」から入力してください。" : null;

    public async Task<(ICalendarClient Client, UserInfo Me)> ConnectAsync(
        IReadOnlyDictionary<string, string> values, bool interactive, CancellationToken ct)
    {
        var client = new IcsCalendarClient(http, IcsCalendarClient.Normalize(values[Url])!, zone);
        return (client, await client.GetMeAsync(ct));
    }

    public Task SignOutAsync(IReadOnlyDictionary<string, string> values) => Task.CompletedTask;
}
