using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using TeamScheduleChart.Core;
using TeamScheduleChart.GoogleCalendar;
using TeamScheduleChart.Graph;
using TeamScheduleChart.Ics;
using TeamScheduleChart.Stub;
using TeamScheduleChart.Themes;
using TeamScheduleChart.ViewModels;
using TeamScheduleChart.Views;

namespace TeamScheduleChart;

public partial class App : Application
{
    /// <summary>
    /// 起動時の引数（開発用）:
    /// --data フォルダ … 設定の置き場を変える。
    /// --no-workmanage … WorkManage のデータがあっても使わない。
    /// </summary>
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        var dataIndex = Array.IndexOf(e.Args, "--data");
        var dataDirectory = dataIndex >= 0 && dataIndex + 1 < e.Args.Length
            ? e.Args[dataIndex + 1]
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TeamScheduleChart");
        // サインインの情報はこの PC でしか使えないので、PC 間で同期されない場所に置く
        var signInDirectory = dataIndex >= 0
            ? dataDirectory
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeamScheduleChart");
        var store = new SettingsStore(Path.Combine(dataDirectory, "settings.json"));
        var isFirstRun = !File.Exists(store.Path);
        var settings = store.Load(out var warning);
        ThemeManager.Apply(settings.Theme);

        if (isFirstRun) settings.Teams = StubCalendarClient.CreateSampleTeams();

        // 予定表の種類を増やすときは、ここに加える
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var connector = new CalendarConnector(
        [
            new OutlookCalendarProvider(http, (tenant, client, scopes) => new MsalSignIn(tenant, client, scopes, signInDirectory), TimeProvider.System),
            // 会社のアカウントと混ざらないよう、サインインの情報は別の場所に置く
            new PersonalOutlookProvider(http, (client, scopes) => new MsalSignIn("consumers", client, scopes, Path.Combine(signInDirectory, "personal")), TimeProvider.System),
            new GoogleCalendarProvider(http, (id, secret) => new GoogleSignIn(id, secret, signInDirectory)),
            new IcsCalendarProvider(http, TimeZoneInfo.Local),
            new StubCalendarProvider(TimeProvider.System),
        ], settings);
        var calendars = new WorkManageCalendarProvider(
            e.Args.Contains("--no-workmanage") ? null : ReadWorkManageDataPath());

        var window = new MainWindow { DataContext = new MainViewModel(settings, store, connector, calendars) { Notice = warning } };
        MainWindow = window;
        window.Show();
        await window.ConnectAsync(interactive: false);
    }

    private static string? ReadWorkManageDataPath()
    {
        try
        {
            return WorkManage.SettingClass.DataPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "TeamScheduleChart", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = Current.MainWindow?.IsVisible == true;
    }
}
