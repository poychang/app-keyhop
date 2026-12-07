using KeyHop.Core;

namespace KeyHop.Platform;

// Owned by the input message thread: Shell_NotifyIcon and the popup menu must run on the thread that owns the window.
internal sealed unsafe class TrayIcon : IDisposable
{
    internal const uint Callback = 0x8011;
    internal const int OpenCommand = 3, AuthorizeCommand = 1, QuitCommand = 2;
    private const uint Add = 0, Modify = 1, Delete = 2;
    private const uint IconMessage = 1, IconImage = 2, IconTip = 4, IconBalloon = 0x10;
    private readonly nint _window;
    private readonly Dictionary<ConnectionLevel, nint> _icons = [];
    private ConnectionSummary _summary;

    private TrayIcon(nint window, ConnectionSummary summary)
    {
        _window = window;
        _summary = summary;
    }

    public bool Added { get; private set; }

    public static TrayIcon Create(nint window, ConnectionSummary summary)
    {
        if (sizeof(NativeInput.NotifyIconData) != 976 || sizeof(NativeInput.IconInfo) != 32)
            throw new ProbeFailure("系統匣結構大小不符；此發佈僅支援 Windows x64。");
        var tray = new TrayIcon(window, summary);
        try
        {
            foreach (var (level, color) in new[]
            {
                (ConnectionLevel.Fault, 0xD13438u), (ConnectionLevel.Unavailable, 0x8A8A8Au),
                (ConnectionLevel.Waiting, 0xE0A800u), (ConnectionLevel.NeedsAuthorization, 0xE0A800u),
                (ConnectionLevel.Ready, 0x2D7DD2u), (ConnectionLevel.Remote, 0x2EA043u)
            })
                tray._icons[level] = CreateIcon(color);
            tray.Added = tray.Notify(Add, IconMessage | IconImage | IconTip);
            return tray;
        }
        catch
        {
            tray.Dispose();
            throw;
        }
    }

    // Re-adds the icon after Explorer restarts or when the first add found no taskbar.
    public bool Restore()
    {
        Added = Notify(Add, IconMessage | IconImage | IconTip);
        return Added;
    }

    public void Update(ConnectionSummary summary, StatusNotice? notice)
    {
        _summary = summary;
        if (!Added)
        {
            Restore();
            return;
        }
        Notify(Modify, IconMessage | IconImage | IconTip);
        if (notice is { } value)
            Notify(Modify, IconBalloon, value);
    }

    public int ShowMenu()
    {
        nint menu = NativeInput.CreatePopupMenu();
        if (menu == 0)
            throw NativeInput.Error("建立系統匣選單");
        try
        {
            Append(menu, 0x3, 0, _summary.Headline);
            Append(menu, 0x800, 0, null);
            Append(menu, 0, OpenCommand, "開啟 KeyHop");
            if (_summary.CanAuthorizeRemembered)
                Append(menu, 0, AuthorizeCommand, "授權已重新連線的 iPad");
            Append(menu, 0, QuitCommand, "結束 KeyHop");
            if (NativeInput.GetPhysicalCursorPos(out var position) == 0)
                throw NativeInput.Error("讀取選單位置");
            // The menu closes on outside clicks only when its owner is foreground.
            NativeInput.SetForegroundWindow(_window);
            int command = NativeInput.TrackPopupMenu(menu, 0x100 | 0x2, position.X, position.Y, 0, _window, 0);
            NativeInput.PostMessage(_window, 0, 0, 0);
            return command;
        }
        finally
        {
            NativeInput.DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (Added)
        {
            Notify(Delete, 0);
            Added = false;
        }
        foreach (nint icon in _icons.Values)
            NativeInput.DestroyIcon(icon);
        _icons.Clear();
    }

    private static void Append(nint menu, uint flags, nuint id, string? text)
    {
        if (NativeInput.AppendMenu(menu, flags, id, text) == 0)
            throw NativeInput.Error("加入系統匣選單項目");
    }

    private bool Notify(uint message, uint flags, StatusNotice? notice = null)
    {
        var data = new NativeInput.NotifyIconData
        {
            Size = (uint)sizeof(NativeInput.NotifyIconData),
            Window = _window,
            Id = 1,
            Flags = flags,
            CallbackMessage = Callback,
            Icon = _icons.GetValueOrDefault(_summary.Level)
        };
        Copy(_summary.Tooltip, data.Tip, 128);
        if (notice is { } value)
        {
            Copy(value.Message, data.Info, 256);
            Copy("KeyHop", data.InfoTitle, 64);
            data.InfoFlags = value.Warning ? 2u : 1u;
        }
        return NativeInput.ShellNotifyIcon(message, data) != 0;
    }

    private static void Copy(string text, char* destination, int capacity)
    {
        int length = Math.Min(text.Length, capacity - 1);
        for (int i = 0; i < length; i++)
            destination[i] = text[i];
        destination[length] = '\0';
    }

    private static nint CreateIcon(uint rgb)
    {
        const int size = 32;
        uint[] pixels = new uint[size * size];
        byte[] mask = new byte[size * size / 8];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                double dx = x - 15.5, dy = y - 15.5, distance = Math.Sqrt(dx * dx + dy * dy);
                if (distance <= 13)
                    pixels[y * size + x] = distance > 11 ? 0xFFFFFFFFu : 0xFF000000u | rgb;
            }
        }
        nint color, monochrome;
        fixed (uint* colorBits = pixels)
            color = NativeInput.CreateBitmap(size, size, 1, 32, colorBits);
        if (color == 0)
            throw NativeInput.Error("建立系統匣圖示點陣圖");
        fixed (byte* maskBits = mask)
            monochrome = NativeInput.CreateBitmap(size, size, 1, 1, maskBits);
        if (monochrome == 0)
        {
            NativeInput.DeleteObject(color);
            throw NativeInput.Error("建立系統匣圖示遮罩");
        }
        try
        {
            nint icon = NativeInput.CreateIconIndirect(new() { IsIcon = 1, Mask = monochrome, Color = color });
            return icon != 0 ? icon : throw NativeInput.Error("建立系統匣圖示");
        }
        finally
        {
            NativeInput.DeleteObject(color);
            NativeInput.DeleteObject(monochrome);
        }
    }
}
