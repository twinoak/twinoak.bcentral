using System.Security.Cryptography;
using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Store;

namespace BCentral.Hub.Http;

// This hub as a device: its hubId (the store's deviceId, minted on first start), its signing key
// pair and its public key as a JWK (GET /.well-known/bcentral-hub.json), its name and role.
public sealed class HubIdentityInfo : IDisposable
{
    public HubIdentityInfo(SqliteStore store, HubOptions options)
    {
        HubId = store.Identity.DeviceId;
        // The same key the store signs the hub's own entries with (P4-16).
        Key = DeviceKeys.FromPkcs8(store.HubKey().Pkcs8PrivateKey);
        PublicKey = store.PublicKey;
        Name = options.Name;
        Role = options.Role;
    }

    public string HubId { get; }
    public ECDsa Key { get; }
    public JsonObject PublicKey { get; }
    public string Name { get; }
    public string Role { get; }

    public void Dispose()
    {
        Key.Dispose();
    }
}

// The app build's version, read from <app>/version.txt when the Dockerfile wrote one.
public sealed class AppInfo
{
    public AppInfo(string? directory)
    {
        Directory = directory;
        var versionFile = directory is null ? null : Path.Combine(directory, "version.txt");
        Version = versionFile is not null && File.Exists(versionFile) ? File.ReadAllText(versionFile).Trim() : "dev";
    }

    public string? Directory { get; }
    public string Version { get; }
}
