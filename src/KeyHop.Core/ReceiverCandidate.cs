namespace KeyHop.Core;

public sealed record ReceiverCandidate(string Id, string Name, bool Paired, bool? Connected, bool Keyboard, bool Mouse)
{
    public string? SessionDeviceId { get; init; }
    public string ConnectionDescription => Connected switch { true => "已連線", false => "未連線", null => "未知" };

    public string? SelectionError(IReadOnlyList<ReceiverCandidate> current, byte[]? remembered)
    {
        var live = current.FirstOrDefault(c => c.Id == Id);
        if (live is null || live.Name != Name)
            return "選取的接收端已離開或更名。請重新執行 receivers 並核對身分。";
        if (remembered is not null && !RememberedReceiver.Matches(remembered, Id))
            return "這不是已記住的接收端。若要改用其他裝置，請先執行 forget。";
        if (remembered is null && current.Count(r => StringComparer.OrdinalIgnoreCase.Equals(r.Name, Name)) > 1)
            return "清單中有同名接收端，無法僅憑名稱確認身分。請在 iPad 調整裝置名稱以區分，再重新執行 receivers；不要猜編號。";
        if (!live.Paired)
            return "此 BLE 接收端尚未配對。請核對兩端的系統配對提示。";
        if (!live.Keyboard || !live.Mouse)
            return "Windows 配對或連線不代表 HID 就緒。請重新連線並等待同一接收端的鍵盤與滑鼠訂閱，再執行 receivers。";
        return null;
    }
}
