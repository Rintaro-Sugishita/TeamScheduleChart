using System.Windows;
using FrostNova.Core.Wpf.Theming;
using TeamScheduleChart.Core;
using TeamScheduleChart.ViewModels;

namespace TeamScheduleChart.Themes;

/// <summary>配色を切り替える。FrostNova の配色と、このアプリの配色（Light.xaml / Dark.xaml）をそろえて替える。</summary>
public static class ThemeManager
{
    /// <summary>アプリに足した配色。前が FrostNova、後ろがこのアプリのもの。</summary>
    private static readonly List<ResourceDictionary> Added = [];
    private static bool _isDark;

    static ThemeManager()
    {
        // 「Windows に合わせる」のとき、Windows の設定が変わったことも同じイベントで届く
        FrostNovaTheme.Changed += () => Application.Current?.Dispatcher.Invoke(Refresh);
    }

    public static void Apply(AppTheme theme)
    {
        FrostNovaTheme.Mode = theme switch
        {
            AppTheme.Light => FrostNovaThemeMode.Light,
            AppTheme.Dark => FrostNovaThemeMode.Dark,
            _ => FrostNovaThemeMode.System,
        };
        Refresh();
    }

    /// <summary>タイトルバーの明暗も配色に合わせる。ウィンドウのコンストラクターで呼ぶ。</summary>
    public static void Follow(Window window) => window.SourceInitialized += (_, _) => FrostNovaTheme.ApplyTitleBar(window);

    private static void Refresh()
    {
        var isDark = FrostNovaTheme.IsDark;
        if (Added.Count > 0 && _isDark == isDark) return;
        _isDark = isDark;

        // 表示中の画面にも行き渡るよう、FrostNova の配色は入れ子の辞書を替え終えた後に足し直させる。
        // このアプリの配色は、その一部を上書きするので最後に置く
        var merged = Application.Current.Resources.MergedDictionaries;
        foreach (var dictionary in Added) merged.Remove(dictionary);
        FrostNovaTheme.ApplyToApplication();
        var colors = new ResourceDictionary { Source = new Uri($"/TeamScheduleChart;component/Themes/{(isDark ? "Dark" : "Light")}.xaml", UriKind.Relative) };
        Added.Clear();
        Added.AddRange([merged[^1], colors]);
        merged.Add(colors);

        EventPalette.UseColors(isDark);
        foreach (Window window in Application.Current.Windows) FrostNovaTheme.ApplyTitleBar(window);
    }
}
