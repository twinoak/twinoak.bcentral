using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;

namespace BCentral.Hub.Auth;

// A device is an ECDSA P-256 key pair; the API carries public keys as JWKs (DevicePublicKey) and
// signatures as IEEE P1363 r||s, base64url without padding (sync-protocol.md, "Signatures"). The
// primitives live in Core (Signing: the same key signs and verifies journal entries, P4-16);
// this is the login's view of them.
public static class DeviceKeys
{
    // The bytes a login signs: nonce + "|" + origin + "|" + unixTime.
    public static byte[] LoginMessage(string nonce, string origin, long unixTime)
    {
        return Encoding.UTF8.GetBytes(nonce + "|" + origin + "|" + unixTime.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    // The JWK as the hub stores it: kty, crv, x, y and nothing else.
    public static JsonObject ToJwk(ECDsa key)
    {
        return Signing.ToJwk(key);
    }

    // Null when the JWK is not a P-256 point the runtime accepts.
    public static ECDsa? FromJwk(JsonObject jwk)
    {
        return Signing.FromJwk(jwk);
    }

    // The key's identity for the public_key_in_use check: "x|y".
    public static string Thumbprint(JsonObject jwk)
    {
        return Signing.Thumbprint(jwk);
    }

    public static bool Verify(JsonObject jwk, byte[] message, string signatureBase64Url)
    {
        return Signing.Verify(jwk, message, signatureBase64Url);
    }

    public static string Sign(ECDsa key, byte[] message)
    {
        return Signing.Sign(key, message);
    }

    public static ECDsa FromPkcs8(byte[] pkcs8)
    {
        return Signing.FromPkcs8(pkcs8);
    }
}
