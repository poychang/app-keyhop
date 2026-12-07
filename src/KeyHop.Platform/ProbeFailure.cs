using System.Runtime.InteropServices;

namespace KeyHop.Platform;

internal sealed class ProbeFailure(string message) : Exception(message);

internal static class ProbeErrors
{
    public static bool IsStorageFailure(Exception exception) =>
        exception is IOException or InvalidDataException or UnauthorizedAccessException or System.Security.SecurityException;

    public static bool IsPlatformFailure(Exception exception) =>
        exception is COMException or UnauthorizedAccessException or System.ComponentModel.Win32Exception;

    public static void WritePlatformFailure(string operation, Exception exception)
    {
        if (exception is System.ComponentModel.Win32Exception native)
            Console.Error.WriteLine($"錯誤：{operation}失敗（Win32 {native.NativeErrorCode}）：{native.Message}。輸入目的地：Windows。");
        else
            Console.Error.WriteLine($"錯誤：{operation}失敗（HRESULT 0x{exception.HResult:X8}）。本機輸入仍留在 Windows。");
    }
}
