using System.Security.Cryptography;

namespace StickFlash.Core;

public static class Hashing
{
    /// <summary>Streams the file so large images don't load into memory at once.</summary>
    public static string Sha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4 << 20, FileOptions.SequentialScan);
        using var sha = SHA256.Create();
        return Convert.ToHexStringLower(sha.ComputeHash(stream));
    }
}
