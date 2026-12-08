using System.Security.Cryptography;
using System.Text.Json.Nodes;
using BCentral.Hub.Core.Merge;

namespace BCentral.Hub.Core.Journal;

// Signed journal entries (P4-16; sync-protocol.md "Signatures"; docs/security.md "Signed
// entries"). A device is an ECDSA P-256 key pair; the API carries public keys as JWKs
// (DevicePublicKey: kty, crv, x, y) and signatures as IEEE P1363 r||s, base64url without
// padding — 86 characters. An entry is signed over the RFC 8785 canonical form of the entry
// object without its `signature` member, as UTF-8: the hub signs its own entries here, verifies
// everyone's on ingest (Signatures), and the CLI and the portal verify a journal after the fact
// (JournalVerifier). The HTTP layer's DeviceKeys is the same code for the login signature.
public static class Signing
{
    public const int CoordinateBytes = 32;
    public const string SignatureField = "signature";

    // A key a re-enrolment replaced stays in the device row's previousKeys with `validUntil` =
    // the rotation + this (P5-10, docs/open-questions.md 3.8): a browser that wrote offline
    // before its key moved has a week to push; a stolen key does not write for ever.
    public const string ValidUntilField = "validUntil";
    public static readonly TimeSpan PreviousKeyLifetime = TimeSpan.FromDays(7);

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

    // A private key as a JWK (d, x, y): the test fixtures under contract/examples/jcs carry one.
    public static ECDsa FromPrivateJwk(JsonObject jwk)
    {
        var d = Base64Url.TryDecode(Fields.String(jwk, "d")) ?? throw new ArgumentException("the JWK has no d", nameof(jwk));
        var x = Base64Url.TryDecode(Fields.String(jwk, "x")) ?? throw new ArgumentException("the JWK has no x", nameof(jwk));
        var y = Base64Url.TryDecode(Fields.String(jwk, "y")) ?? throw new ArgumentException("the JWK has no y", nameof(jwk));
        return ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = d,
            Q = new ECPoint { X = x, Y = y },
        });
    }

    public static ECDsa FromPkcs8(byte[] pkcs8)
    {
        var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(pkcs8, out _);
        return key;
    }

    // The key's identity for the public_key_in_use check: "x|y".
    public static string Thumbprint(JsonObject jwk)
    {
        return Fields.RequireString(jwk, "x") + "|" + Fields.RequireString(jwk, "y");
    }

    public static string Sign(ECDsa key, byte[] message)
    {
        return Base64Url.Encode(key.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    public static bool Verify(ECDsa key, byte[] message, string signatureBase64Url)
    {
        var signature = Base64Url.TryDecode(signatureBase64Url);
        if (signature is null || signature.Length != 2 * CoordinateBytes)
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

    public static bool Verify(JsonObject jwk, byte[] message, string signatureBase64Url)
    {
        using var key = FromJwk(jwk);
        return key is not null && Verify(key, message, signatureBase64Url);
    }

    // --- entries ------------------------------------------------------------------------------

    // The bytes an entry's signature covers: the entry without `signature`, canonical, UTF-8.
    public static byte[] EntryBytes(JsonObject entry)
    {
        var unsigned = Fields.Clone(entry);
        unsigned.Remove(SignatureField);
        return Jcs.Bytes(unsigned);
    }

    // The signature of `entry` by `key`; the entry itself is not touched.
    public static string SignEntry(ECDsa key, JsonObject entry)
    {
        return Sign(key, EntryBytes(entry));
    }

    // Whether the entry's signature verifies against one of `keys` (the device's current key and
    // the ones a re-enrolment replaced). False for an unsigned entry.
    public static bool VerifyEntry(JsonObject entry, IEnumerable<ECDsa> keys)
    {
        var signature = Fields.String(entry, SignatureField);
        if (signature is null)
        {
            return false;
        }
        var bytes = EntryBytes(entry);
        foreach (var key in keys)
        {
            if (Verify(key, bytes, signature))
            {
                return true;
            }
        }
        return false;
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

// The keys of one device as a verifier holds them: the current key first, then the ones earlier
// enrolments used (Device.previousKeys, each with the `validUntil` its rotation gave it, P5-10),
// each parsed once. Disposable: the ECDsa handles.
public sealed class DeviceKeyRing : IDisposable
{
    // A key a re-enrolment replaced, and until when a client may still push what it signed.
    public sealed record PreviousKey(ECDsa Key, DateTimeOffset? ValidUntil);

    private readonly List<ECDsa> keys = [];
    private readonly List<PreviousKey> previousKeys = [];

    public DeviceKeyRing(JsonObject device)
    {
        DeviceId = Fields.RequireString(device, "deviceId");
        Name = Fields.String(device, "name") ?? DeviceId;
        Role = Fields.String(device, "role") ?? "";
        Revoked = Fields.Boolean(device, "revoked") ?? false;
        if (device["publicKey"] is JsonObject current)
        {
            Current = Signing.FromJwk(current);
            if (Current is not null)
            {
                keys.Add(Current);
            }
        }
        if (device["previousKeys"] is JsonArray previous)
        {
            foreach (var node in previous)
            {
                if (node is JsonObject jwk && Signing.FromJwk(jwk) is { } key)
                {
                    keys.Add(key);
                    var until = Fields.String(jwk, Signing.ValidUntilField);
                    previousKeys.Add(new PreviousKey(key, until is not null && Timestamps.TryParse(until, out var at) ? at : null));
                }
            }
        }
    }

    public string DeviceId { get; }
    public string Name { get; }
    public string Role { get; }
    public bool Revoked { get; }
    // The key the device signs with now; null when the row's key is not a P-256 point.
    public ECDsa? Current { get; }
    public IReadOnlyList<PreviousKey> Previous => previousKeys;
    // Every key, current first: what a verification after the fact checks against.
    public IReadOnlyList<ECDsa> Keys => keys;

    public void Dispose()
    {
        foreach (var key in keys)
        {
            key.Dispose();
        }
    }
}

// The signature rule on ingest (sync-protocol.md "Signatures"; the HTTP layer's Ownership calls
// it after the device is known): an entry whose signature does not verify against the claimed
// device's keys is bad_signature; one that verifies only against a key a re-enrolment replaced
// is key_rotated once that key's validUntil has passed (P5-10: seven days after the rotation);
// an unsigned entry is signature_required while the association requires signatures, and
// accepted otherwise. Null: the entry passes.
public static class Signatures
{
    // `now` is the hub's clock when the entry comes from a client (a staff or admin session):
    // the moment a previous key's validUntil is held against. Null — a hub's push, a peer's
    // page — asks nothing of validUntil: the hub that first took the entry judged it, and a
    // previous key verifies what it signed for ever (validUntil is a rule for a client's push,
    // not a verification rule).
    public static string? Judge(JsonObject entry, DeviceKeyRing device, bool required, DateTimeOffset? now = null)
    {
        var signature = Fields.String(entry, Signing.SignatureField);
        if (signature is null)
        {
            return required ? RejectReasons.SignatureRequired : null;
        }
        var bytes = Signing.EntryBytes(entry);
        if (device.Current is not null && Signing.Verify(device.Current, bytes, signature))
        {
            return null;
        }
        foreach (var previous in device.Previous)
        {
            if (!Signing.Verify(previous.Key, bytes, signature))
            {
                continue;
            }
            if (now is null)
            {
                return null;
            }
            // A previous key without a readable validUntil is one whose time cannot be shown to
            // hold: refused, as an expired one is.
            return previous.ValidUntil is { } until && now.Value <= until ? null : RejectReasons.KeyRotated;
        }
        return RejectReasons.BadSignature;
    }
}
