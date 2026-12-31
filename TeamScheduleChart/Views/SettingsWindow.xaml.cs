using System.Windows;
using TeamScheduleChart.Themes;
using TeamScheduleChart.ViewModels;

namespace TeamScheduleChart.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        ThemeManager.Follow(this);
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (((SettingsViewModel)DataContext).Validate()) DialogResult = true;
    }
}
