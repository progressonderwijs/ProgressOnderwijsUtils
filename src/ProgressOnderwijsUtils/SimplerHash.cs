namespace ProgressOnderwijsUtils;

/// <summary>
/// Unsalted MD5 hex digests, for non-security purposes such as cache keys or change detection.
/// Do not use for passwords, tokens or integrity checks against an adversary: MD5 is fast and not collision resistant.
/// </summary>
public static class SimplerHash
{
    /// <summary>
    /// Whether <paramref name="hashString"/> is the (lowercase hex) MD5 digest of <paramref name="plainText"/>. Compares in constant time.
    /// Not suitable for verifying passwords or for integrity checks against an adversary; see <see cref="SimplerHash"/>.
    /// </summary>
    public static bool MD5VerifyHash(string plainText, string hashString)
        => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(hashString), Encoding.UTF8.GetBytes(MD5ComputeHash(plainText)));

    /// <summary>
    /// The lowercase hex MD5 digest of the UTF-8 encoding of <paramref name="plainText"/>. Not suitable for security purposes; see <see cref="SimplerHash"/>.
    /// </summary>
    public static string MD5ComputeHash(string plainText)
        => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(plainText)));
}
