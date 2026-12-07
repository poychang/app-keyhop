using System.Collections.ObjectModel;
using KeyHop.Core;
using KeyHop.Platform;

namespace KeyHop.App.Models;

public enum StatusKind
{
    Stopped,
    Fault,
    Waiting,
    NeedsAuthorization,
    Ready,
    Remote
}

// All state the pages bind to. Service callbacks arrive on background threads and are marshalled by _post.
public sealed partial class AppModel : ObservableObject
{
    private readonly Action<Action> _post;
    private readonly AppSettingsStore _store = AppSettingsStore.ForCurrentUser();
    private ServiceSnapshot _snapshot = ServiceSnapshot.Stopped;
    private AppSettings _settings;
    private bool _busy;
    private string? _error;
    private bool _receiversRefreshed;
    private IReadOnlyList<StepRow> _steps = [];

    public AppModel(Action<Action> post, ActivityLog log)
    {
        _post = post;
        Log = log;
        _settings = _store.Load();
        Service = new KeyHopService(_settings);
        Service.SnapshotChanged += snapshot => _post(() => ApplySnapshot(snapshot));
        Service.OpenRequested += () => _post(() => OpenRequested?.Invoke());
        Service.QuitRequested += () => _post(() => QuitRequested?.Invoke());
        RebuildSteps();
    }

    public KeyHopService Service { get; }
    public ActivityLog Log { get; }
    public ObservableCollection<ReceiverRow> Receivers { get; } = [];

    public event Action? OpenRequested;
    public event Action? QuitRequested;
    public event Action? ThemeChanged;

    public AppSettings Settings => _settings;
    public bool IsRunning => _snapshot.Running;
    public bool NotRunning => !IsRunning;
    public bool Busy => _busy;
    public bool IsIdle => !_busy;
    public string ReceiverHint => _receiversRefreshed
        ? "沒有找到已配對的 BLE 接收端。請先在 iPad「設定 > 藍牙」連線這台電腦，再重新整理。"
        : "按「重新整理」列出 Windows 已配對的接收端。";
    public bool CanStart => !IsRunning && !Busy;
    public bool CanStop => IsRunning && !Busy;
    public bool ShowAuthorizeRemembered => IsRunning && !Busy && _snapshot.Summary.CanAuthorizeRemembered;
    public bool ReceiversRefreshed => _receiversRefreshed;
    public bool ShowReceiverHint => !_receiversRefreshed || Receivers.Count == 0;
    public bool PairingNeedsService => !IsRunning;
    public IReadOnlyList<StepRow> Steps => _steps;

    public string? ErrorMessage => _error;
    public bool HasError => _error is not null;

    public string Headline => IsRunning ? _snapshot.Summary.Headline : "KeyHop 尚未啟用";

    public string Detail => IsRunning
        ? _snapshot.Summary.Detail
        : "輸入維持在 Windows。按下「啟用」才會開始藍牙廣播並接管邊緣切換；授權 iPad 仍須由你手動確認。";

    public StatusKind Kind => !IsRunning ? StatusKind.Stopped : _snapshot.Summary.Level switch
    {
        ConnectionLevel.Fault or ConnectionLevel.Unavailable => StatusKind.Fault,
        ConnectionLevel.Waiting => StatusKind.Waiting,
        ConnectionLevel.NeedsAuthorization => StatusKind.NeedsAuthorization,
        ConnectionLevel.Ready => StatusKind.Ready,
        _ => StatusKind.Remote
    };

    public string Glyph => Kind switch
    {
        StatusKind.Stopped => "\uE7E8",
        StatusKind.Fault => "\uE783",
        StatusKind.Waiting => "\uE916",
        StatusKind.NeedsAuthorization => "\uE72E",
        StatusKind.Ready => "\uE73E",
        _ => "\uE765"
    };

    public string ShortcutsText =>
        $"切換 {_settings.Shortcuts.ToggleText} · 返回 {_settings.Shortcuts.ReturnText}";

    public string EdgeText => _settings.Edge switch
    {
        EdgeMode.Left => "螢幕最左側",
        EdgeMode.Right => "螢幕最右側",
        _ => "螢幕最左或最右側（自動判斷）"
    };

    public async Task StartAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await RunAsync(async () =>
        {
            await Service.StartAsync(timeout.Token);
            Log.Add("KeyHop 已啟用；輸入仍在 Windows。");
        });
        if (IsRunning)
            await RefreshReceiversAsync();
    }

    public Task StopAsync() => RunAsync(async () =>
    {
        await Service.StopAsync();
        Receivers.Clear();
        _receiversRefreshed = false;
        Raise(nameof(ReceiversRefreshed));
        Raise(nameof(ShowReceiverHint));
        Raise(nameof(ReceiverHint));
        Log.Add("KeyHop 已停止；輸入在 Windows。");
    });

    public Task AuthorizeRememberedAsync() => RunAsync(async () =>
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await Service.AuthorizeRememberedAsync(timeout.Token);
        await ReloadReceiversAsync();
    });

    public Task RefreshReceiversAsync() => RunAsync(ReloadReceiversAsync);

    public Task AuthorizeAsync(ReceiverRow row) => RunAsync(async () =>
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await Service.AuthorizeAsync(row.Info.Id, timeout.Token);
        await ReloadReceiversAsync();
    });

    public Task RememberAsync() => RunAsync(async () =>
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await Service.RememberAsync(timeout.Token);
        await ReloadReceiversAsync();
    });

    public Task ForgetAsync() => RunAsync(async () =>
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await Service.ForgetAsync(timeout.Token);
        await ReloadReceiversAsync();
    });

    public async Task ChangeSettingsAsync(Func<AppSettings, AppSettings> change)
    {
        var next = change(_settings);
        if (next == _settings)
            return;
        bool applied = false;
        await RunAsync(async () =>
        {
            await Service.ApplySettingsAsync(next);
            applied = true;
            try
            {
                _store.Save(next);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Add($"設定已套用，但無法儲存（HRESULT 0x{exception.HResult:X8}）；下次啟動會使用先前儲存的設定。", true);
                SetError("設定已套用，但無法儲存到個人設定目錄；下次啟動會使用先前儲存的設定。");
            }
        });
        bool themeChanged = applied && next.Theme != _settings.Theme;
        if (applied)
            _settings = next;
        // Always notify so controls snap back to the effective value when the change was rejected.
        Raise(nameof(Settings));
        Raise(nameof(ShortcutsText));
        Raise(nameof(EdgeText));
        if (themeChanged)
            ThemeChanged?.Invoke();
        if (applied)
            RefreshStatusProperties();
    }

    public void DismissError() => SetError(null);

    public void ReportError(Exception exception)
    {
        string message = exception is KeyHopException ? exception.Message : $"發生未預期的錯誤（HRESULT 0x{exception.HResult:X8}）。輸入仍留在 Windows。";
        Log.Add(message, true);
        SetError(message);
    }

    public async Task ShutdownAsync()
    {
        try
        {
            await Service.DisposeAsync();
        }
        catch (Exception exception)
        {
            Log.Add($"結束時停止服務失敗：{exception.Message}", true);
        }
    }

    private async Task ReloadReceiversAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var infos = await Service.RefreshReceiversAsync(timeout.Token);
        Receivers.Clear();
        foreach (var info in infos)
            Receivers.Add(new ReceiverRow(info, IsRunning));
        _receiversRefreshed = true;
        Raise(nameof(ReceiversRefreshed));
        Raise(nameof(ShowReceiverHint));
        Raise(nameof(ReceiverHint));
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy)
            return;
        SetBusy(true);
        SetError(null);
        try
        {
            await action();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            ReportError(exception is OperationCanceledException
                ? new KeyHopException("操作逾時。輸入仍留在 Windows；請確認藍牙與 iPad 狀態後再試。")
                : exception);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ApplySnapshot(ServiceSnapshot snapshot)
    {
        _snapshot = snapshot;
        RefreshStatusProperties();
        if (Receivers.Count > 0 && Receivers[0].Running != IsRunning)
        {
            var rows = Receivers.Select(r => r with { Running = IsRunning }).ToList();
            Receivers.Clear();
            foreach (var row in rows)
                Receivers.Add(row);
        }
    }

    private void RefreshStatusProperties()
    {
        RebuildSteps();
        foreach (string name in new[]
        {
            nameof(IsRunning), nameof(NotRunning), nameof(Headline), nameof(Detail), nameof(Kind), nameof(Glyph), nameof(CanStart),
            nameof(CanStop), nameof(ShowAuthorizeRemembered), nameof(PairingNeedsService), nameof(Steps)
        })
        {
            Raise(name);
        }
    }

    private void RebuildSteps()
    {
        var inputs = _snapshot.Inputs;
        var progress = SetupProgress.Evaluate(new SetupInputs(IsRunning, inputs.State == ReceiverState.Ready,
            inputs.Authorized, inputs.State, inputs.Remote));
        string toggle = _settings.Shortcuts.ToggleText;
        string[] titles = ["啟用 KeyHop", "在 iPad 配對", "授權接收端", "開始使用"];
        string[] details =
        [
            "開始藍牙廣播，讓 iPad 找得到這台電腦。",
            "在 iPad「設定 > 藍牙」點選這台電腦並完成配對。",
            "到「配對」頁核對是你的 iPad，再手動授權。",
            $"把滑鼠推到螢幕最左或最右側進入 iPad，或按 {toggle}。"
        ];
        _steps = progress.Select(p => new StepRow((int)p.Step + 1, titles[(int)p.Step], details[(int)p.Step], p.Status)).ToList();
    }

    private void SetBusy(bool value)
    {
        if (_busy == value)
            return;
        _busy = value;
        Raise(nameof(Busy));
        Raise(nameof(IsIdle));
        Raise(nameof(CanStart));
        Raise(nameof(CanStop));
        Raise(nameof(ShowAuthorizeRemembered));
    }

    private void SetError(string? message)
    {
        if (_error == message)
            return;
        _error = message;
        Raise(nameof(ErrorMessage));
        Raise(nameof(HasError));
    }
}
