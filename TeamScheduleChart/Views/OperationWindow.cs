using System.Windows;
using TeamScheduleChart.Themes;
using TeamScheduleChart.ViewModels;

namespace TeamScheduleChart.Views;

/// <summary>予定を変更する画面の共通部分。変更が終わったときだけ自分で閉じる。</summary>
public abstract class OperationWindow : Window
{
    protected OperationWindow()
    {
        ThemeManager.Follow(this);
        Closed += (_, _) => ViewModel.Cancel();
    }

    private OperationViewModel ViewModel => (OperationViewModel)DataContext;

    protected async void OnExecuteClick(object sender, RoutedEventArgs e)
    {
        // 送信中に閉じられていることがある
        if (await ViewModel.ExecuteAsync() && IsVisible) DialogResult = true;
    }
}
