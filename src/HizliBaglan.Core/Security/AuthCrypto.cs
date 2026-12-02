using System.Security.Cryptography;
using System.Text;

namespace HizliBaglan.Core.Security;

public static class AuthCrypto
{
    private const string PasswordAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string GenerateDeviceId()
    {
        int number = RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000);
        return number.ToString();
    }

    public static string NormalizeDeviceId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        Span<char> digits = stackalloc char[raw.Length];
        int n = 0;
        foreach (char c in raw)
        {
            if (c >= '0' && c <= '9')
                digits[n++] = c;
        }
        return new string(digits[..n]);
    }

    public static string FormatDeviceId(string? raw)
    {
        string d = NormalizeDeviceId(raw);
        if (d.Length != 9) return d;
        return $"{d[..3]} {d[3..6]} {d[6..9]}";
    }

    public static string GeneratePassword(int length = 6)
    {
        Span<char> chars = stackalloc char[length];
        for (int i = 0; i < length; i++)
        {
            chars[i] = PasswordAlphabet[RandomNumberGenerator.GetInt32(PasswordAlphabet.Length)];
        }
        return new string(chars);
    }

    public static string GenerateRandomKey(int byteLength = 18)
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(byteLength);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    public static byte[] GenerateSalt(int length = 16) => RandomNumberGenerator.GetBytes(length);

    public static byte[] GenerateNonce(int length = 32) => RandomNumberGenerator.GetBytes(length);

    public static byte[] ComputePasswordKey(string password, ReadOnlySpan<byte> salt)
    {
        return Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password ?? string.Empty),
            salt,
            10_000,
            HashAlgorithmName.SHA256,
            32);
    }

    public static byte[] ComputeChallengeHmac(ReadOnlySpan<byte> passwordKey, ReadOnlySpan<byte> nonce)
    {
        return HMACSHA256.HashData(passwordKey, nonce);
    }

    public static bool VerifyHmac(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual)
    {
        if (expected.Length == 0 || expected.Length != actual.Length)
            return false;
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    public static bool ConstantTimeEqualsString(string? a, string? b)
    {
        if (a is null || b is null) return false;
        byte[] ba = Encoding.UTF8.GetBytes(a);
        byte[] bb = Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    /// <summary>
    /// Validates and resolves a relative path inside baseDir, strictly preventing directory traversal.
    /// </summary>
    public static string SanitizeRelativePath(string relativePath, string baseDir)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new InvalidOperationException("Empty relative path.");

        if (Path.IsPathRooted(relativePath))
            throw new InvalidOperationException("Rooted paths are not allowed.");

        string normalizedRel = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        string[] segments = normalizedRel.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            throw new InvalidOperationException("Invalid relative path.");

        char[] invalidNameChars = Path.GetInvalidFileNameChars();
        foreach (string seg in segments)
        {
            if (seg == "." || seg == ".." || seg.IndexOfAny(invalidNameChars) >= 0)
                throw new InvalidOperationException($"Unsafe path segment: {seg}");
        }

        string fullBase = Path.GetFullPath(baseDir);
        if (!fullBase.EndsWith(Path.DirectorySeparatorChar))
            fullBase += Path.DirectorySeparatorChar;

        string combined = Path.GetFullPath(Path.Combine(fullBase, Path.Combine(segments)));
        if (!combined.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Path escapes target directory.");

        return combined;
    }
}
