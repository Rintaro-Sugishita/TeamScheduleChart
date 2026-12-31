using TeamScheduleChart.Core;

namespace TeamScheduleChart.Stub;

public sealed class StubCalendarProvider(TimeProvider time) : ICalendarProvider
{
    public string Id => Team.SampleProvider;
    public string Name => "見本データ";
    public string Description => "架空の予定を表示します。どこにも接続せず、変更はアプリを終了すると元に戻ります。";
    public bool IsSample => true;
    public bool HasSignIn => false;
    public bool IsReadOnly(IReadOnlyDictionary<string, string> values) => false;
    public IReadOnlyList<ConnectionField> Fields => [];

    public string? Validate(IReadOnlyDictionary<string, string> values) => null;

    public Task<(ICalendarClient Client, UserInfo Me)> ConnectAsync(
        IReadOnlyDictionary<string, string> values, bool interactive, CancellationToken ct) =>
        Task.FromResult<(ICalendarClient, UserInfo)>((new StubCalendarClient(time), StubCalendarClient.Me));

    public Task SignOutAsync(IReadOnlyDictionary<string, string> values) => Task.CompletedTask;
}
