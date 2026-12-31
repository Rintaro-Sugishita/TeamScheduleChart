using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TeamScheduleChart.Core;

namespace TeamScheduleChart.ViewModels;

/// <summary>人か予定表を検索して追加する欄。add は追加した結果の知らせを返す。</summary>
/// <param name="forCalendars">チームに並べる予定表を探すか。false なら、予定に招待する人を探す。</param>
public sealed partial class UserSearch(ICalendarClient client, bool forCalendars, Func<UserInfo, string> add) : ObservableObject
{
    private CancellationTokenSource _searching = new();

    private readonly UserLookup _lookup = forCalendars ? client.CalendarLookup : client.UserLookup;

    public string Hint => _lookup switch
    {
        UserLookup.Mail => "メールアドレス",
        UserLookup.CalendarName => "予定表の名前",
        UserLookup.Url => "予定表の URL",
        _ => "名前かメールアドレス",
    };
    public ObservableCollection<UserInfo> Results { get; } = [];
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial string Message { get; set; } = "";

    [RelayCommand]
    private void Add(UserInfo user) => Message = add(user);

    [RelayCommand]
    private async Task SearchAsync()
    {
        _searching.Cancel();
        var cts = _searching = new CancellationTokenSource();
        Results.Clear();
        if (string.IsNullOrWhiteSpace(Query))
        {
            Message = $"{Hint}を入力してください。";
            return;
        }
        Message = "検索しています…";
        try
        {
            var users = await (forCalendars ? client.SearchCalendarsAsync(Query.Trim(), cts.Token) : client.SearchUsersAsync(Query.Trim(), cts.Token));
            if (cts.IsCancellationRequested) return;
            foreach (var user in users) Results.Add(user);
            Message = users.Count > 0 ? "" : _lookup switch
            {
                UserLookup.Mail => "名前では検索できません。メールアドレスを最後まで入力してください。",
                UserLookup.Url => "「https://」か「webcal://」で始まる URL を入力してください。",
                _ => "見つかりませんでした。",
            };
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Message = $"検索に失敗しました。{ex.Message}";
        }
    }
}
