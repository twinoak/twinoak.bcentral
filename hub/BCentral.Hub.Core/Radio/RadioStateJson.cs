using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio.Protocol;

namespace BCentral.Hub.Core.Radio;

// The contract's RadioState, QueueState, ActiveSend and CompanionContact shapes
// (sync-api.openapi.yaml), built from the supervisor's reading, the queue and the outbox. The
// same object goes out on GET /radio/state and as the `radio` event.
public static class RadioStateJson
{
    // `heldMessages`: what the radio heard and the store has not yet taken (P5-30, Inbox).
    public static JsonObject State(RadioState state, RadioOptions options, ContactsLoaded? contacts, QueueSnapshot queue, ActiveSend? active, int heldMessages)
    {
        return new JsonObject
        {
            ["connected"] = state.IsConnected,
            ["state"] = RadioWords.Of(state.Connection),
            ["reason"] = state.Reason is null ? null : RadioWords.Of(state.Reason.Value),
            ["lastHeardAt"] = state.LastHeardAt is null ? null : Timestamps.Wire(state.LastHeardAt.Value),
            ["blindAfterSeconds"] = Math.Max(1, (int)Math.Round(state.BlindAfter.TotalSeconds)),
            ["selfInfo"] = state.SelfInfo is null ? null : SelfInfo(state.SelfInfo, state.DeviceInfo),
            ["clockDriftSeconds"] = state.ClockDriftSeconds,
            ["companionClock"] = state.CompanionClock?.ToJson(),
            ["contacts"] = contacts is null ? null : new JsonObject { ["known"] = contacts.Known, ["registered"] = contacts.Registered, ["max"] = contacts.Max },
            ["queue"] = Queue(queue, active, options),
            ["heldMessages"] = heldMessages,
            ["at"] = Timestamps.Wire(state.At),
        };
    }

    private static JsonObject SelfInfo(SelfInfo self, DeviceInfo? device)
    {
        var json = new JsonObject
        {
            ["publicKey"] = self.PublicKey,
            ["name"] = self.Name,
            ["txPower"] = self.TxPower,
            ["maxTxPower"] = self.MaxTxPower,
            ["radioFreqKhz"] = self.RadioFreqKhz,
            ["radioBwHz"] = self.RadioBwHz,
            ["radioSf"] = self.RadioSf,
            ["radioCr"] = self.RadioCr,
        };
        if (device is not null)
        {
            if (device.FirmwareVersion.Length > 0)
            {
                json["firmwareVersion"] = device.FirmwareVersion;
            }
            if (device.ManufacturerModel.Length > 0)
            {
                json["manufacturerModel"] = device.ManufacturerModel;
            }
            if (device.MaxContacts > 0)
            {
                json["maxContacts"] = device.MaxContacts;
            }
        }
        return json;
    }

    public static JsonObject Queue(QueueSnapshot queue, ActiveSend? active, RadioOptions options)
    {
        var errors = new JsonObject();
        foreach (var pair in queue.Errors.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            errors[pair.Key] = pair.Value;
        }
        return new JsonObject
        {
            ["phase"] = QueueSnapshot.PhaseWord(queue.Phase),
            ["waiting"] = new JsonArray(queue.Waiting.Select(id => (JsonNode)id).ToArray()),
            ["sending"] = queue.Sending,
            ["active"] = active is null ? null : Active(active),
            ["nextTransmissionAt"] = queue.NextTransmissionAt is null ? null : Timestamps.Wire(queue.NextTransmissionAt.Value),
            // A number, not rounded (P5-02): a gap under a second is a gap.
            ["gapSeconds"] = options.Gap.TotalSeconds,
            ["batches"] = new JsonArray(queue.Batches.Select(batch => (JsonNode)new JsonObject
            {
                ["id"] = batch.Id,
                ["createdAt"] = Timestamps.Wire(batch.CreatedAt),
                ["restored"] = batch.Restored,
                ["messageIds"] = new JsonArray(batch.MessageIds.Select(id => (JsonNode)id).ToArray()),
            }).ToArray()),
            ["errors"] = errors,
        };
    }

    private static JsonObject Active(ActiveSend active)
    {
        return new JsonObject
        {
            ["messageId"] = active.MessageId,
            ["attempt"] = active.Attempt,
            ["maxAttempts"] = active.MaxAttempts,
            ["phase"] = ActiveSend.PhaseWord(active.Phase),
            ["deadlineAt"] = active.DeadlineAt is null ? null : Timestamps.Wire(active.DeadlineAt.Value),
        };
    }

    // One row of the companion's table as the register picker reads it.
    public static JsonObject Contact(Contact contact, string? registerEntryId)
    {
        return new JsonObject
        {
            ["publicKey"] = contact.PublicKey,
            ["name"] = contact.Name,
            ["type"] = contact.Type,
            ["flags"] = contact.Flags,
            ["outPathLen"] = contact.OutPathLen,
            ["lastAdvertAt"] = contact.LastAdvert == 0 ? null : Timestamps.Wire(DateTimeOffset.FromUnixTimeSeconds(contact.LastAdvert)),
            ["lastModifiedAt"] = contact.LastMod == 0 ? null : Timestamps.Wire(DateTimeOffset.FromUnixTimeSeconds(contact.LastMod)),
            ["registerEntryId"] = registerEntryId,
        };
    }
}
