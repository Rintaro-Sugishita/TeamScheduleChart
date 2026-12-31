using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using FrostNova.TimeRangeChart.Wpf;
using TeamScheduleChart.Themes;
using TeamScheduleChart.ViewModels;

namespace TeamScheduleChart.Views;

public partial class MainWindow : Window
{
    /// <summary>これより狭いと 1 時間の予定を読めないので、横スクロールに切り替える。</summary>
    private const double MinHourWidth = 18;
    private const double ZoomPerNotch = 1.2;

    private EventBar? _dragged;
    private string? _scrolledMonth;
    private double? _zoomAnchor;

    public MainWindow()
    {
        InitializeComponent();
        ThemeManager.Follow(this);
        // 空いた所のクリックは、チャートの中のスクロール領域が処理済みにすることがある
        Chart.AddHandler(MouseLeftButtonDownEvent, new MouseButtonEventHandler(OnChartMouseDown), handledEventsToo: true);
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel old) old.PropertyChanged -= OnViewModelPropertyChanged;
            if (e.NewValue is MainViewModel vm) vm.PropertyChanged += OnViewModelPropertyChanged;
        };
    }

    private MainViewModel ViewModel => (MainViewModel)DataContext;

    /// <summary>予定表に接続し、画面の中身を差し替えて読み込む。</summary>
    public async Task ConnectAsync(bool interactive)
    {
        if (await ViewModel.ConnectAsync(interactive) is not { } next) return;
        _scrolledMonth = null;
        DataContext = next;
        await next.StartAsync();
    }

    private async void OnConnectClick(object sender, RoutedEventArgs e)
    {
        await ConnectAsync(interactive: true);
        // サインインで前に出たブラウザーから戻す
        Activate();
    }

    private void OnCopyRequestClick(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        try
        {
            Clipboard.SetText(ViewModel.ApprovalRequest!);
            button.Content = "依頼文をコピーしました";
        }
        catch (COMException)
        {
            // ほかのアプリがクリップボードを使っている
            button.Content = "コピーできませんでした。もう一度押してください";
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Rows)) QueueUpdateHourWidth();
        if (e.PropertyName != nameof(MainViewModel.IsLoading) || ViewModel.IsLoading) return;

        // 月の後半でも今日の行が見えるよう、その月を開いたときだけ送る。読み直しでは動かさない
        var month = ViewModel.IsMonth ? ViewModel.PeriodText : null;
        if (month == _scrolledMonth) return;
        _scrolledMonth = month;
        if (month is not null) Dispatcher.BeginInvoke(ScrollToToday, DispatcherPriority.ContextIdle);
    }

    private void ScrollToToday()
    {
        // 見えている範囲の上から 3 分の 2 の辺りに置き、前後の日も見えるようにする
        var today = ViewModel.Rows.ToList().FindIndex(r => r is DayRow { IsToday: true });
        if (today >= 0) Chart.ScrollToRow(today, 0.66);
    }

    private void OnChartAreaSizeChanged(object sender, SizeChangedEventArgs e) => QueueUpdateHourWidth();

    // スライダーでは、見えている範囲の中央を動かさずに拡大する
    private void OnZoomChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded) UpdateHourWidth(_zoomAnchor ?? Chart.GetViewportBounds().Width / 2);
    }

    private void OnChartMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        e.Handled = true;
        ZoomAt(e.GetPosition(Chart).X - Chart.GetViewportBounds().Left, e.Delta / (double)Mouse.MouseWheelDeltaForOneLine);
    }

    /// <summary>指した時刻を画面の同じ位置に保ったまま拡大・縮小する。</summary>
    private void ZoomAt(double chartX, double notches)
    {
        if (_dragged is not null || Chart.GetViewportBounds() is not { Width: > 0 and var width }) return;
        _zoomAnchor = Math.Clamp(chartX, 0, width);
        ZoomSlider.Value *= Math.Pow(ZoomPerNotch, notches);
        _zoomAnchor = null;
    }

    // 見えている幅は配置が終わらないと決まらない
    private void QueueUpdateHourWidth() => Dispatcher.BeginInvoke(() => UpdateHourWidth(anchorX: 0), DispatcherPriority.Loaded);

    /// <param name="anchorX">幅を変えても時刻を動かさない位置（チャート本体の左端から）。</param>
    private void UpdateHourWidth(double anchorX)
    {
        if (!IsLoaded || ViewModel.Timeline is not { } timeline || Chart.GetViewportBounds() is not { Width: > 0 and var width }) return;
        var fit = width / timeline.Length.TotalHours;
        var hourWidth = Math.Max(fit, MinHourWidth) * ZoomSlider.Value;
        if (hourWidth <= fit + 0.01) Chart.AutoFitWidth = true;
        else Chart.ZoomTo(hourWidth, anchorX);
        foreach (var bar in ViewModel.Rows.SelectMany(r => r.Bars)) bar.SetHourWidth(hourWidth);
    }

    private void OnDayClicked(DateOnly day) => ViewModel.OpenDay(day);

    private void OnDayRowClick(object sender, RoutedEventArgs e) =>
        ViewModel.OpenDay(((DayRow)((FrameworkElement)sender).DataContext).Day);

    private void OnDragStart(object? sender, DragDropRangeEventArgs e)
    {
        // キーボードでは 15 分ごとに確認が出てしまうので、時間は動かさせない
        if (Mouse.LeftButton != MouseButtonState.Pressed || e.DragData is not EventBar bar)
        {
            e.Cancel = true;
            return;
        }
        _dragged = bar;
        ViewModel.BeginDrag();
    }

    // チャートがマウスの移動を処理する前に、押されているキーに合わせて刻みを決める
    private void OnChartPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragged is not null) SetDragStep(Keyboard.Modifiers);
    }

    private void SetDragStep(ModifierKeys modifiers)
    {
        var minutes = modifiers switch { ModifierKeys.Control => 5, ModifierKeys.Shift => 30, _ => 15 };
        Chart.MinSpan = TimeSpan.FromMinutes(minutes);
        DragStepText.Text = minutes == 15 ? "15 分単位（Ctrl: 5 分、Shift: 30 分）" : $"{minutes} 分単位";
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (!e.IsRepeat) UpdateDragStep(e.Key);
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        base.OnPreviewKeyUp(e);
        UpdateDragStep(e.Key);
    }

    // マウスを止めたままキーを押したり離したりしても、すぐ新しい刻みに合わせ直す
    private void UpdateDragStep(Key key)
    {
        if (_dragged is null || key is not (Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift)) return;
        SetDragStep(Keyboard.Modifiers);
        Mouse.Captured?.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseMoveEvent });
    }

    private void OnChartMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragged?.DroppedPeriod is not { } period)
        {
            DragPopup.IsOpen = false;
            return;
        }
        var position = e.GetPosition(ChartArea);
        DragText.Text = EventBar.Format(period);
        DragPopup.HorizontalOffset = position.X + 14;
        DragPopup.VerticalOffset = position.Y - 56;
        DragPopup.IsOpen = true;
    }

    private void OnChartLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_dragged is null) return;
        _dragged = null;
        DragPopup.IsOpen = false;
        // バーはチャートより先にマウスを放す。チャートがドロップを処理し終えてから行を作り直す
        Dispatcher.BeginInvoke(ViewModel.EndDrag);
    }

    private void OnDragEnd(object? sender, DragDropRangeEventArgs e)
    {
        // チャートがマウスを放してから確認を出す
        if (e.DragData is EventBar bar) Dispatcher.BeginInvoke(() => ConfirmMove(bar));
    }

    // キーボードでは動かさせない（OnDragStart と同じ）
    private void OnPreviewRowChange(object? sender, DropOnRowEventArgs e) => e.Cancel = _dragged is null;

    // 月表示で別の日へ動かした。このときは TaskDragEnd が来ない
    private void OnRowDrop(object? sender, DropOnRowEventArgs e)
    {
        if (e.TaskObject is EventBar bar) Dispatcher.BeginInvoke(() => ConfirmMove(bar));
    }

    private async void ConfirmMove(EventBar bar)
    {
        if (bar.DroppedPeriod is not { } period) return;
        var operation = ViewModel.CreateMove(bar, period);
        var isMoved = new ConfirmWindow { Owner = this, DataContext = operation }.ShowDialog() == true;
        if (isMoved) ViewModel.ShowMoved(bar.Event, period);
        if (operation.Attempted) await ViewModel.ReloadChangedAsync();
        else ViewModel.RestoreBars();
    }

    private void OnAcceptClick(object sender, RoutedEventArgs e) =>
        Operate(new ConfirmWindow(), ViewModel.CreateResponse(BarOf(sender), accept: true));

    private void OnDeclineClick(object sender, RoutedEventArgs e) =>
        Operate(new ConfirmWindow(), ViewModel.CreateResponse(BarOf(sender), accept: false));

    // ダブルクリックで編集を開く。編集できない予定では、読み取り専用で開く
    private void OnBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;
        var bar = BarOf(sender);
        // チャートに渡すと、2 回目のクリックでドラッグが始まってしまう
        e.Handled = true;
        Dispatcher.BeginInvoke(() => Operate(new EventEditorWindow(), ViewModel.CreateEditor(bar)));
    }

    private void OnNewCanExecute(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = DataContext is MainViewModel { CanCreate: true };

    private void OnNewExecuted(object sender, ExecutedRoutedEventArgs e) => Operate(new EventEditorWindow(), ViewModel.CreateNew());

    // 自分の行の空いた所をダブルクリックしたら、その時刻から予定を追加する
    private void OnChartMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || e.OriginalSource is not FrameworkElement source || source.DataContext is EventBar
            || source.TemplatedParent is ScrollBar or Thumb or RepeatButton or Track) return;
        var body = Chart.GetViewportBounds();
        var position = e.GetPosition(Chart);
        // 見出しや、最後の行より下では、前に選んだ行が残っている
        if (!body.Contains(position) || position.Y > body.Top + Chart.ContentHeight || Chart.SelectedRowItem is not IChartRow row) return;
        if (ViewModel.CreateNewAt(row, Chart.XToTime(position.X - body.Left)) is not { } editor) return;
        e.Handled = true;
        Dispatcher.BeginInvoke(() => Operate(new EventEditorWindow(), editor));
    }

    private void OnEditClick(object sender, RoutedEventArgs e) =>
        Operate(new EventEditorWindow(), ViewModel.CreateEditor(BarOf(sender)));

    private void OnDeleteClick(object sender, RoutedEventArgs e) =>
        Operate(new ConfirmWindow(), ViewModel.CreateDeletion(BarOf(sender)));

    private static EventBar BarOf(object element) => (EventBar)((FrameworkElement)element).DataContext;

    private async void Operate(OperationWindow window, OperationViewModel operation)
    {
        window.Owner = this;
        window.DataContext = operation;
        window.ShowDialog();
        if (operation.Attempted) await ViewModel.ReloadChangedAsync();
    }

    private async void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        var settings = ViewModel.CreateSettingsViewModel();
        var isSaved = new SettingsWindow { Owner = this, DataContext = settings }.ShowDialog() == true;
        if (isSaved)
        {
            ThemeManager.Apply(settings.Theme);
            await ViewModel.ApplySettingsAsync(settings);
        }
        // サインアウトしただけなら、すぐにサインインを求めない
        if (isSaved && settings.IsConnectionChanged) await ConnectAsync(interactive: true);
        else if (settings.IsSignedOut) await ConnectAsync(interactive: false);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        try
        {
            ViewModel.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"設定を保存できませんでした。{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
