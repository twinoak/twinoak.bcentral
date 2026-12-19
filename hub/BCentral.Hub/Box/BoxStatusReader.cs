using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BCentral.Hub.Auth;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Http;

namespace BCentral.Hub.Box;

// GET /box/status and the `box` event: the agent's status.json with the hub's own facts merged in
// — the radio's connection state into the agent's radio block, the reason behind the GNSS fix
// into its time block, the peers from the store. Before
// the agent has written anything the answer is the little the hub knows: its mode and a closed
// presence window, never a faked block.
public sealed class BoxStatusReader
{
    private readonly BoxFiles files;
    private readonly HubOptions options;
    private readonly SqliteStore store;
    private readonly RadioSupervisor radio;
    private readonly HomeAssociation home;
    private readonly TimeProvider clock;
    private readonly LastApplyAnswer lastApply;

    public BoxStatusReader(BoxFiles files, HubOptions options, SqliteStore store, RadioSupervisor radio, HomeAssociation home, TimeProvider clock, LastApplyAnswer lastApply)
    {
        this.files = files;
        this.options = options;
        this.store = store;
        this.radio = radio;
        this.home = home;
        this.clock = clock;
        this.lastApply = lastApply;
    }

    public JsonObject Current()
    {
        var status = files.ReadJson(files.Status) ?? new JsonObject
        {
            ["mode"] = options.Mode,
            ["at"] = Timestamps.Wire(clock.GetUtcNow()),
            ["presence"] = new JsonObject { ["open"] = false, ["until"] = null },
        };
        if (status["at"] is null)
        {
            // `at` is the time of the agent's last write; a file without it says so by its mtime.
            status["at"] = Timestamps.Wire(File.GetLastWriteTimeUtc(files.Status));
        }
        if (status["radio"] is JsonObject radioBlock)
        {
            radioBlock["state"] = RadioWords.Of(radio.State.Connection);
        }
        if (status["time"] is JsonObject timeBlock)
        {
            // Why the fix is what it is (P5-17): the hub's own latest reading, null without one.
            var state = radio.State;
            timeBlock["gnssFixReason"] = state.IsConnected ? state.CompanionClock?.GnssFixReason : null;
        }
        // The agent's last apply with the passwords item as the hub answered it (P5-35), when
        // the hub's answer is of the same apply.
        if (status["lastApply"] is JsonObject agentApply && lastApply.For(Fields.String(agentApply, "at")) is { } answered)
        {
            status["lastApply"] = answered;
        }
        status["peers"] = new JsonArray(store.Peers(home.AssociationId)
            .OrderBy(p => Fields.RequireString(p, "pairedAt"), StringComparer.Ordinal)
            .Select(p => (JsonNode)p)
            .ToArray());
        // A box that took over from a backup (P5-12) says so for as long as it lives: which copy,
        // whether the internet hub knows the successor, whether the old box was seen since.
        if (Takeover.Status(store, home.AssociationId) is { } takeover)
        {
            // The agent's own sighting (P5-19): the old box's access point on the wifi, seen with
            // no uplink and before the old box has written a line. Its address is carried, and
            // its time where no entry of the old box has told the hub the same already.
            if (status["backup"] is JsonObject backup && backup["takeover"] is JsonObject restored)
            {
                var seen = Fields.String(restored, "oldBoxSeenAt");
                var bssid = Fields.String(restored, "oldBoxBssid");
                var sighted = seen is not null && Timestamps.TryParse(seen, out _);
                var address = sighted && bssid is not null && UpdateAudit.IsBssid(bssid) ? bssid : null;
                // What is not a time or an address is not passed on as one, in either block.
                if (restored.ContainsKey("oldBoxSeenAt"))
                {
                    restored["oldBoxSeenAt"] = sighted ? seen : null;
                }
                if (restored.ContainsKey("oldBoxBssid"))
                {
                    restored["oldBoxBssid"] = address;
                }
                if (sighted)
                {
                    takeover["oldBoxSeenAt"] ??= seen;
                    takeover["oldBoxBssid"] = address;
                }
                // Whether the agent has an address to know the old box by (P5-24): a yes or a
                // no is carried; anything else is not passed on.
                if (Fields.Boolean(restored, "oldBoxWatched") is { } watched)
                {
                    takeover["oldBoxWatched"] = watched;
                }
                else
                {
                    restored.Remove("oldBoxWatched");
                }
                // The box the copy is of (P5-25), from its manifest: a box name, or null; a value
                // that is neither is not passed on, in either block.
                if (restored.ContainsKey("previousBoxName"))
                {
                    var named = Fields.String(restored, "previousBoxName");
                    var previousBoxName = named is not null && BoxNames.IsValid(named) ? named : null;
                    restored["previousBoxName"] = previousBoxName;
                    takeover["previousBoxName"] = previousBoxName;
                }
            }
            status["takeover"] = takeover;
        }
        return status;
    }
}

// The contract's BoxName (P5-25: the box a takeover's copy is of, as the agent reports it).
internal static partial class BoxNames
{
    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]{0,30}[a-z0-9])?\z")]
    private static partial Regex Pattern();

    public static bool IsValid(string value)
    {
        return Pattern().IsMatch(value);
    }
}
