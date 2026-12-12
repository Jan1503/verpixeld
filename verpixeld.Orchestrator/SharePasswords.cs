using System.Security.Cryptography;
using System.Text;

namespace verpixeld.Orchestrator;

/// <summary>Encrypts the passwords of network shares with the key in <c>.share_key</c> (AES, the IV in front).</summary>
public sealed class SharePasswords(byte[] key)
{
    private const int IvLength = 16;

    /// <summary>The key of a folder, or null when it has none.</summary>
    public static SharePasswords? Open(string file) => File.Exists(file) ? new SharePasswords(File.ReadAllBytes(file)) : null;

    public static SharePasswords OpenOrCreate(string file)
    {
        if (Open(file) is { } existing) return existing;
        var key = RandomNumberGenerator.GetBytes(32);
        FileHelper.AtomicWriteAllBytes(file, key);
        if (!OperatingSystem.IsWindows())
            try { File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a volume without rights */ }
        return new SharePasswords(key);
    }

    public string Encrypt(string password)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return Convert.ToBase64String([.. aes.IV, .. aes.EncryptCbc(Encoding.UTF8.GetBytes(password), aes.IV)]);
    }

    /// <summary>Null when it was encrypted with another key.</summary>
    public string? Decrypt(string encrypted)
    {
        try
        {
            var data = Convert.FromBase64String(encrypted);
            using var aes = Aes.Create();
            aes.Key = key;
            return Encoding.UTF8.GetString(aes.DecryptCbc(data.AsSpan(IvLength), data.AsSpan(0, IvLength)));
        }
        catch (Exception e) when (e is FormatException or CryptographicException or ArgumentException)
        {
            return null;
        }
    }
}
