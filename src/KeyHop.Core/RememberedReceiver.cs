using System.Security.Cryptography;
using System.Text;

namespace KeyHop.Core;

// A local selection hint, never a credential or permission to send input.
public sealed class RememberedReceiver(string path)
{
    private const int SaltLength = 16;
    private const int RecordLength = SaltLength + SHA256.HashSizeInBytes;

    public byte[]? Load()
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length != RecordLength)
                throw new InvalidDataException("Invalid receiver record.");
            var record = new byte[RecordLength];
            stream.ReadExactly(record);
            return record;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public static bool Matches(byte[] record, string id) =>
        record.Length == RecordLength && CryptographicOperations.FixedTimeEquals(
            record.AsSpan(SaltLength), Fingerprint(record.AsSpan(0, SaltLength), id));

    public void Save(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var existing = Load();
        if (existing is not null)
        {
            if (!Matches(existing, id))
                throw new InvalidOperationException("Forget the previous receiver before choosing another.");
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] salt = RandomNumberGenerator.GetBytes(SaltLength);
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temporary, [.. salt, .. Fingerprint(salt, id)]);
            File.Move(temporary, path, overwrite: false);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public void Clear()
    {
        try { File.Delete(path); }
        catch (DirectoryNotFoundException) { /* Already absent. */ }
    }

    private static byte[] Fingerprint(ReadOnlySpan<byte> salt, string id) =>
        HMACSHA256.HashData(salt, Encoding.UTF8.GetBytes(id));
}
