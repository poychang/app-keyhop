using System.Runtime.InteropServices;

namespace KeyHop.Probe;

internal sealed class ProbeFailure(string message) : Exception(message);

internal static class ProbeErrors
{
    public static bool IsStorageFailure(Exception exception) =>
        exception is IOException or InvalidDataException or UnauthorizedAccessException or System.Security.SecurityException;

    public static bool IsPlatformFailure(Exception exception) =>
        exception is COMException or UnauthorizedAccessException;

    public static void WritePlatformFailure(string operation, Exception exception) =>
        Console.Error.WriteLine($"錯誤：{operation}失敗（HRESULT 0x{exception.HResult:X8}）。本機輸入仍留在 Windows。");
}
