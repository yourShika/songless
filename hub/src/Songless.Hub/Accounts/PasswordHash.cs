using System.Security.Cryptography;
using System.Text;

namespace Songless.Hub.Accounts;

/// <summary>How the account's password is kept (PBKDF2, never itself) and what makes a good one.</summary>
public static class PasswordHash
{
    /// <summary>What new hashes take. A record with fewer is hashed again when its password was right.</summary>
    public const int Iterations = 600_000;
    public const int MinLength = 12, MaxLength = 128, MaxNameLength = 32;
    private const int SaltBytes = 16, HashBytes = 32;
    /// <summary>Without the letters and digits that look alike (i, l, 1, o, 0).</summary>
    private const string Letters = "abcdefghjkmnpqrstuvwxyz23456789";

    /// <summary>What an account that doesn't exist is checked against, so it takes as long as a wrong password.</summary>
    internal static readonly (string Salt, string Hash) Nobody = (Convert.ToBase64String(new byte[SaltBytes]), Convert.ToBase64String(new byte[HashBytes]));

    /// <summary>Salt and hash, base64.</summary>
    public static (string Salt, string Hash) Create(string password, int iterations = Iterations)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        return (Convert.ToBase64String(salt), Convert.ToBase64String(Derive(password, salt, iterations)));
    }

    public static bool Verify(string password, string salt, int iterations, string hash) =>
        CryptographicOperations.FixedTimeEquals(Derive(password, Convert.FromBase64String(salt), iterations), Convert.FromBase64String(hash));

    private static byte[] Derive(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, HashBytes);

    /// <summary>A name as it is stored and compared.</summary>
    public static string Name(string? typed) => (typed ?? "").Trim().ToLowerInvariant();

    /// <summary>Why this can't be an account, for people; null when it can.</summary>
    public static string? Problem(string name, string password)
    {
        if (name.Length is 0 or > MaxNameLength || !name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '_' or '-'))
            return $"the name must be 1-{MaxNameLength} letters (a-z), digits, dots, dashes or underscores";
        if (password.Length is < MinLength or > MaxLength) return $"the password must have {MinLength}-{MaxLength} characters";
        // Different keyboards write the same umlaut differently.
        if (!password.All(c => c is >= ' ' and <= '~')) return "the password may only have plain letters, digits and signs (no umlauts or accents)";
        return string.Equals(password, name, StringComparison.OrdinalIgnoreCase) ? "the password must not be the name" : null;
    }

    /// <summary>A password to keep in a password manager: 20 letters and digits in four groups, about 99 bits.</summary>
    public static string Generate() => string.Join('-', Enumerable.Range(0, 4).Select(_ => RandomNumberGenerator.GetString(Letters, 5)));
}
