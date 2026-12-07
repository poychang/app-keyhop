namespace KeyHop.Core;

public enum ConnectionLevel
{
    Fault,
    Unavailable,
    Waiting,
    NeedsAuthorization,
    Ready,
    Remote
}

public readonly record struct ConnectionInputs(
    bool BridgeAvailable,
    bool Remote,
    bool Authorized,
    ReceiverState State,
    bool HasRemembered,
    bool RememberedReady,
    ShortcutSettings? Shortcuts = null);

public readonly record struct StatusNotice(string Message, bool Warning);

// What the tray shows: input destination plus whether the receiver could take input, never input content.
public sealed record ConnectionSummary(ConnectionLevel Level, string Headline, string Detail, bool CanAuthorizeRemembered)
{
    private const int MaximumTooltipLength = 127;

    public string Tooltip
    {
        get
        {
            string text = $"KeyHop：{Headline}";
            return text.Length <= MaximumTooltipLength ? text : text[..(MaximumTooltipLength - 1)] + "…";
        }
    }

    public static ConnectionSummary Create(ConnectionInputs inputs)
    {
        var shortcuts = inputs.Shortcuts ?? ShortcutSettings.Default;
        if (!inputs.BridgeAvailable)
            return new(ConnectionLevel.Fault, "輸入橋接已停用",
                "Windows 輸入已放行。請結束 KeyHop 後重新啟動。", false);
        if (inputs.Remote)
            return new(ConnectionLevel.Remote, "輸入目的地：iPad", $"{shortcuts.ReturnText} 可立即返回 Windows。", false);
        if (inputs.State == ReceiverState.Unavailable)
            return new(ConnectionLevel.Unavailable, "藍牙廣播未運作",
                "輸入留在 Windows。請確認藍牙已開啟，再結束並重新啟動 KeyHop。", false);
        if (inputs.Authorized)
        {
            if (inputs.State == ReceiverState.Ready)
                return new(ConnectionLevel.Ready, "輸入目的地：Windows；iPad 已就緒",
                    $"從螢幕最左或最右側持續推出，或按 {shortcuts.ToggleText} 切換。", false);
            string reason = inputs.State switch
            {
                ReceiverState.AwaitingChannels => "鍵盤與滑鼠通道未同時連線，iPad 可能已睡眠或超出範圍。",
                ReceiverState.AwaitingPairing => "Windows 未與接收端配對。",
                ReceiverState.Suspended => "接收端已暫停。",
                _ => "授權已被清除。"
            };
            return new(ConnectionLevel.Waiting, "輸入目的地：Windows；iPad 暫時無法使用", $"輸入留在 Windows。{reason}", false);
        }
        if (inputs.RememberedReady)
            return new(ConnectionLevel.NeedsAuthorization, "輸入目的地：Windows；iPad 已重新連線，尚未授權",
                "不會自動切換。確認是手上的 iPad 後，從系統匣選單授權。", true);
        if (inputs.HasRemembered)
            return new(ConnectionLevel.Waiting, "輸入目的地：Windows；等待已記住的 iPad 重新連線",
                "請在 iPad「設定 > 藍牙」點選這台電腦。若仍無法連線，請在 iPad 忽略此裝置後重新配對，必要時也移除 Windows 的舊配對。", false);
        return new(ConnectionLevel.Waiting, "輸入目的地：Windows；尚未授權 iPad",
            "請先在 iPad 配對這台電腦並完成授權；授權後選擇記住，下次可從系統匣或 KeyHop 視窗直接授權。", false);
    }

    // Remote-to-local returns are reported by the bridge with their precise reason.
    public static StatusNotice? Notify(ConnectionSummary? previous, ConnectionSummary current)
    {
        if (previous is null || previous.Level == current.Level)
            return null;
        if (current.Level is ConnectionLevel.Fault or ConnectionLevel.Unavailable)
            return new($"{current.Headline}。{current.Detail}", true);
        if (previous.Level == ConnectionLevel.Ready && current.Level == ConnectionLevel.Waiting)
            return new($"iPad 已中斷或暫停，輸入留在 Windows。{current.Detail}", true);
        if (current.Level == ConnectionLevel.NeedsAuthorization)
            return new($"iPad 已重新連線，輸入仍在 Windows。{current.Detail}", false);
        return null;
    }
}
