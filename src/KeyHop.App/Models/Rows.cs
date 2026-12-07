using KeyHop.Core;
using KeyHop.Platform;

namespace KeyHop.App.Models;

public sealed record StepRow(int Number, string Title, string Description, SetupStatus Status)
{
    public bool IsDone => Status == SetupStatus.Done;
    public bool IsCurrent => Status == SetupStatus.Current;
    public bool IsPending => Status == SetupStatus.Pending;
    public bool ShowNumber => !IsDone;
    public double TextOpacity => IsPending ? 0.6 : 1;
    public string Automation => $"步驟 {Number}：{Title}，{Status switch { SetupStatus.Done => "已完成", SetupStatus.Current => "進行中", _ => "尚未開始" }}";
}

public sealed record ReceiverRow(ReceiverInfo Info, bool Running)
{
    public string Name => Info.Name;

    public string Summary
    {
        get
        {
            var parts = new List<string> { Info.Paired ? "已配對" : "尚未配對" };
            parts.Add(Info.ChannelsReady ? "鍵盤與滑鼠已連線" : Info.Keyboard || Info.Mouse ? "僅部分通道連線" : "通道未連線");
            return string.Join(" · ", parts);
        }
    }

    public string Warning => Info.DuplicateName
        ? "有其他同名裝置，無法僅憑名稱確認身分。請在 iPad 調整裝置名稱後重新整理。"
        : string.Empty;

    public bool HasWarning => Info.DuplicateName;
    public bool Authorized => Info.Authorized;
    public bool Remembered => Info.Remembered;
    public bool CanAuthorize => Running && Info.ChannelsReady && !Info.Authorized;
    public bool CanRemember => Running && Info.Authorized && !Info.Remembered;
    public bool CanForget => Info.Remembered || (Running && Info.Authorized);
    public string Automation => $"{Name}，{Summary}{(Info.Authorized ? "，已授權" : "")}{(Info.Remembered ? "，已記住" : "")}";
}
