using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BCentral.Hub.Http;

namespace BCentral.Hub.Auth;

// PBKDF2-HMAC-SHA256, 600 000 iterations, a 16-byte salt, stored as the versioned string
// `pbkdf2-sha256$<iterations>$<salt b64>$<hash b64>` so the cost can be raised later (a stored
// hash is verified at the cost it names). Compared in constant time.
public static class Passwords
{
    public const string Algorithm = "pbkdf2-sha256";
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public static string Hash(string password, int iterations = Limits.Pbkdf2Iterations)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(iterations, 1);
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, HashBytes);
        return string.Join('$', Algorithm, iterations.ToString(CultureInfo.InvariantCulture), Convert.ToBase64String(salt), Convert.ToBase64String(hash));
    }

    // False for a wrong password and for a stored value that is not one of ours.
    public static bool Verify(string password, string? stored)
    {
        if (stored is null)
        {
            return false;
        }
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != Algorithm)
        {
            return false;
        }
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var iterations) || iterations < 1)
        {
            return false;
        }
        byte[] salt;
        byte[] expected;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expected = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }
        var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
