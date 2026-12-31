using CommunityToolkit.Mvvm.ComponentModel;

namespace TeamScheduleChart.ViewModels;

/// <summary>予定を変更する画面の共通部分。失敗しても画面を閉じず、入力を残してやり直せるようにする。</summary>
public abstract partial class OperationViewModel : ObservableObject
{
    private readonly CancellationTokenSource _cancel = new();

    [ObservableProperty] public partial string? Error { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsBusy { get; private set; }

    public bool IsIdle => !IsBusy;

    /// <summary>変更を送ったか。失敗や中止でも反映されていることがあるので、true なら予定を読み直す。</summary>
    public bool Attempted { get; private set; }

    /// <summary>変更を送る。終わったら true、入力の誤りや失敗なら Error に入れて false を返す。</summary>
    public abstract Task<bool> ExecuteAsync();

    /// <summary>送信中に画面を閉じたとき、待つのをやめる。</summary>
    public void Cancel() => _cancel.Cancel();

    protected async Task<bool> SendAsync(Func<CancellationToken, Task> send)
    {
        if (IsBusy) return false;
        Error = null;
        IsBusy = true;
        Attempted = true;
        try
        {
            await send(_cancel.Token);
            return true;
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            Error = $"変更できませんでした。{ex.Message}";
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
