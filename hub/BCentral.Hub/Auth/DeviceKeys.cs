using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;

namespace BCentral.Hub.Auth;

// A device is an ECDSA P-256 key pair; the API carries public keys as JWKs (DevicePublicKey) and
// signatures as IEEE P1363 r||s, base64url without padding (sync-protocol.md, "Signatures").
public static class DeviceKeys
{
    private const int CoordinateBytes = 32;

    // The bytes a login signs: nonce + "|" + origin + "|" + unixTime.
    public static byte[] LoginMessage(string nonce, string origin, long unixTime)
    {
        return Encoding.UTF8.GetBytes(nonce + "|" + origin + "|" + unixTime.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    // The JWK as the hub stores it: kty, crv, x, y and nothing else.
    public static JsonObject ToJwk(ECDsa key)
    {
        var parameters = key.ExportParameters(false);
        return new JsonObject
        {
            ["kty"] = "EC",
            ["crv"] = "P-256",
            ["x"] = Base64Url.Encode(parameters.Q.X!),
            ["y"] = Base64Url.Encode(parameters.Q.Y!),
        };
    }

    // Null when the JWK is not a P-256 point the runtime accepts.
    public static ECDsa? FromJwk(JsonObject jwk)
    {
        if (Fields.String(jwk, "kty") != "EC" || Fields.String(jwk, "crv") != "P-256")
        {
            return null;
        }
        var x = Base64Url.TryDecode(Fields.String(jwk, "x"));
        var y = Base64Url.TryDecode(Fields.String(jwk, "y"));
        if (x is null || y is null || x.Length != CoordinateBytes || y.Length != CoordinateBytes)
        {
            return null;
        }
        try
        {
            var key = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = x, Y = y },
            });
            // Importing a point that is not on the curve fails on use, not on create.
            key.ExportParameters(false);
            return key;
        }
        catch (Exception error) when (error is CryptographicException or PlatformNotSupportedException)
        {
            // Windows CNG reports a point off the curve as "not valid for this platform".
            return null;
        }
    }

    // The key's identity for the public_key_in_use check: "x|y".
    public static string Thumbprint(JsonObject jwk)
    {
        return Fields.RequireString(jwk, "x") + "|" + Fields.RequireString(jwk, "y");
    }

    public static bool Verify(JsonObject jwk, byte[] message, string signatureBase64Url)
    {
        var signature = Base64Url.TryDecode(signatureBase64Url);
        if (signature is null || signature.Length != 2 * CoordinateBytes)
        {
            return false;
        }
        using var key = FromJwk(jwk);
        if (key is null)
        {
            return false;
        }
        try
        {
            return key.VerifyData(message, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    public static string Sign(ECDsa key, byte[] message)
    {
        return Base64Url.Encode(key.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    public static ECDsa FromPkcs8(byte[] pkcs8)
    {
        var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(pkcs8, out _);
        return key;
    }
}

public static class Base64Url
{
    public static string Encode(byte[] bytes)
    {
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static byte[]? TryDecode(string? text)
    {
        if (text is null || text.Length == 0)
        {
            return null;
        }
        var padded = text.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
        try
        {
            return Convert.FromBase64String(padded);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static string Random(int bytes)
    {
        return Encode(RandomNumberGenerator.GetBytes(bytes));
    }
}
