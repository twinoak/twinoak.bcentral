using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Store;

namespace BCentral.Hub.Sync;

// The association data between hubs (sync-api.openapi.yaml, AssociationData; sync-protocol.md,
// "Login is challenge-response" and "Signatures"): the two password hashes and the
// requireSignatures flag as one version under one updatedAt. The same merge runs on both ends of
// POST /sync/association — the receiver on the body, the caller on the answer:
//   - the newer version replaces the held one, whole;
//   - on equal stamps each side keeps its own hashes, and the requirement is on if either has
//     it on;
//   - a hub that holds no hash for a role has no version of its own and takes the peer's,
//     whatever the stamps.
// A role whose hash changed is logged out here, as POST /admin/password does.
public static class AssociationSync
{
    // What a merge did: whether the peer's version was taken, and the roles whose sessions ended.
    public sealed record Outcome(bool Taken, IReadOnlyList<string> RolesLoggedOut);

    // The AssociationData body of what this hub holds; null while it holds no hash for a role
    // (there is nothing to send: the shape requires both).
    public static JsonObject? Body(AssociationRow? association)
    {
        if (association?.StaffPasswordHash is null || association.AdminPasswordHash is null)
        {
            return null;
        }
        return new JsonObject
        {
            ["staffPasswordHash"] = association.StaffPasswordHash,
            ["adminPasswordHash"] = association.AdminPasswordHash,
            ["requireSignatures"] = association.RequireSignatures,
            ["updatedAt"] = association.UpdatedAt,
        };
    }

    // `data` has the AssociationData shape (the caller checked it against the contract).
    public static Outcome Take(SqliteStore store, string associationId, JsonObject data)
    {
        var held = store.Association(associationId);
        var staff = Fields.RequireString(data, "staffPasswordHash");
        var admin = Fields.RequireString(data, "adminPasswordHash");
        var requireSignatures = Fields.Boolean(data, "requireSignatures") ?? true;
        var updatedAt = Timestamps.Wire(Timestamps.Parse(Fields.RequireString(data, "updatedAt")));
        var incomplete = held?.StaffPasswordHash is null || held.AdminPasswordHash is null;
        var taken = incomplete
            ? store.ReplaceAssociationData(associationId, staff, admin, requireSignatures, updatedAt)
            : store.ReplaceAssociationDataIfNewer(associationId, staff, admin, requireSignatures, updatedAt);
        if (!taken)
        {
            return new Outcome(false, []);
        }
        var changed = new List<string>();
        if (held?.StaffPasswordHash != staff)
        {
            store.DeleteSessionsForRole(associationId, Roles.Staff);
            changed.Add(Roles.Staff);
        }
        if (held?.AdminPasswordHash != admin)
        {
            store.DeleteSessionsForRole(associationId, Roles.Admin);
            changed.Add(Roles.Admin);
        }
        return new Outcome(true, changed);
    }
}
