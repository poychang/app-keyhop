namespace KeyHop.Core;

public readonly record struct StartupDiagnostic(bool CanContinue, string Message)
{
    private static readonly Guid SystemContainer = new("00000000-0000-0000-ffff-ffffffffffff");

    public static StartupDiagnostic AdapterLocation(bool inDock, Guid? container) =>
        inDock ? new(false, "Windows 將藍牙介面標示為位於擴充基座，不符合內建藍牙要求。") :
        container == SystemContainer ? new(true, "內建藍牙識別：Windows 將介面歸在本機系統容器；請仍確認未使用外接轉接器。") :
        new(true, "內建藍牙識別：Windows 容器資訊不足以證實內建。請在裝置管理員與硬體規格核對；無法確認時請勿執行 serve。");

    public static StartupDiagnostic AdvertisingPolicy(object? value) => value switch
    {
        0 => new(false, "Windows 藍牙原則禁止廣播（AllowAdvertising=0），此電腦目前無法使用 KeyHop。請洽系統管理員；不進入配對流程。"),
        1 => new(true, "廣播原則：AllowAdvertising=1；仍須確認實際廣播結果。"),
        null => new(true, "廣播原則：未找到 AllowAdvertising 設定，不代表廣播已成功。"),
        _ => new(false, "Windows 的 AllowAdvertising 設定值無法辨識。請洽系統管理員確認後重試。")
    };
}
