using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TeamScheduleChart.Core;

namespace TeamScheduleChart.ViewModels;

/// <summary>組織内のユーザーを検索して追加する欄。add は追加した結果の知らせを返す。</summary>
public sealed partial class UserSearch(ICalendarClient client, Func<UserInfo, string> add) : ObservableObject
{
    private CancellationTokenSource _searching = new();

    public string Hint => client.FindsUsersByMailOnly ? "メールアドレス" : "名前かメールアドレス";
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
            var users = await client.SearchUsersAsync(Query.Trim(), cts.Token);
            if (cts.IsCancellationRequested) return;
            foreach (var user in users) Results.Add(user);
            Message = users.Count > 0 ? ""
                : client.FindsUsersByMailOnly ? "名前では検索できません。メールアドレスを最後まで入力してください。"
                : "見つかりませんでした。";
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
