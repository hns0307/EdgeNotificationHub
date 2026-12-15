using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace EdgeNotificationHub;

internal sealed class GitHubVault(string path)
{
    private static readonly byte[] Purpose = "EdgeNotificationHub/github/v1"u8.ToArray();

    internal string? Load()
    {
        byte[] encrypted;
        try
        {
            using var input = File.OpenRead(path);
            if (input.Length is <= 0 or > 4096) throw new InvalidDataException();
            encrypted = new byte[input.Length];
            input.ReadExactly(encrypted);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        var bytes = ProtectedData.Unprotect(encrypted, Purpose, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal void Save(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        byte[] encrypted;
        try { encrypted = ProtectedData.Protect(bytes, Purpose, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    internal void Clear() => File.Delete(path);
}
