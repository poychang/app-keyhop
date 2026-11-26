using System.Runtime.InteropServices;

namespace KeyHop.Probe;

internal sealed class ProbeFailure(string message) : Exception(message);

internal static class ProbeErrors
{
    public static bool IsPlatformFailure(Exception exception) =>
        exception is COMException or UnauthorizedAccessException;

    public static void WritePlatformFailure(string operation, Exception exception) =>
        Console.Error.WriteLine($"ERROR: {operation} failed (HRESULT 0x{exception.HResult:X8}). Local input remains in Windows.");
}
