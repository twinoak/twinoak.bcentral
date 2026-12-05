using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;

namespace BCentral.Hub.Core.Merge;

// The rule for the mutable shapes (sync-protocol.md, "Incidents, the register and the devices"):
// the version with the newest updatedAt wins; on equal updatedAt, the version whose RFC 8785
// canonical form sorts higher by code point wins. The loser is replaced, not merged. A pure
// function of the two versions, so every peer keeps the same one.
public static class NewestWins
{
    // Whether `candidate` replaces `held`.
    public static bool Replaces(JsonObject candidate, JsonObject held)
    {
        var candidateAt = Timestamps.Parse(Fields.RequireString(candidate, "updatedAt"));
        var heldAt = Timestamps.Parse(Fields.RequireString(held, "updatedAt"));
        var byTime = candidateAt.CompareTo(heldAt);
        if (byTime != 0)
        {
            return byTime > 0;
        }
        return Canonical.CompareCodePoints(Canonical.Serialize(candidate), Canonical.Serialize(held)) > 0;
    }

    // The winner among two versions.
    public static JsonObject Pick(JsonObject a, JsonObject b)
    {
        return Replaces(a, b) ? a : b;
    }
}
