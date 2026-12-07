using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio.Protocol;

namespace BCentral.Hub.Core.Radio;

// The hub refused a radio request: the contract's error code (sync-api.openapi.yaml, the
// /radio/* descriptions), the HTTP status it goes out with, an English message for the logs and
// the details the code carries (`bytes` and `max` on text_too_long, `counterpartyId` on a
// recipient that cannot be reached). The HTTP layer writes it as the one error body.
public sealed class RadioRefusedException : Exception
{
    public RadioRefusedException(int status, string code, string message, JsonObject? details = null)
        : base(message)
    {
        Status = status;
        Code = code;
        Details = details;
    }

    public int Status { get; }
    public string Code { get; }
    public JsonObject? Details { get; }
}

// The codes the radio routes answer with, spelled once (the contract's words).
public static class RadioErrorCodes
{
    public const string InvalidBody = "invalid_body";
    public const string TextTooLong = "text_too_long";
    public const string NoRecipients = "no_recipients";
    public const string NotFound = "not_found";
    public const string RecipientHasNoRadio = "recipient_has_no_radio";
    public const string IncidentClosed = "incident_closed";
    public const string ContactNotLoadable = "contact_not_loadable";
    public const string WrongStatus = "wrong_status";
    public const string AlreadyQueued = "already_queued";
    public const string NotQueued = "not_queued";
    public const string Transmitting = "transmitting";
    public const string DeliveredIsFinal = "delivered_is_final";
    public const string NoRadioHere = "no_radio_here";
}

// What goes on the air and into the journal (contract/text-protocol.md v2; the port of
// app/src/store/outgoing.ts): the text as typed with the drill prefix in front in a drill
// incident, the 160-byte rule counted in UTF-8, and the drafts of every entry the hub writes as
// the single writer of radio facts. Pure: nothing here touches the store or the radio.
public static class Compose
{
    // The on-air prefix of a drill incident's messages. Not translated: the people reading it on
    // their phones are Danish and the word must be identical everywhere.
    public const string DrillPrefix = "ØVELSE ";

    public const int MaxBytes = Wire.MaxTextLength;

    // The operator the hub writes on an entry no request caused: an incoming message, a
    // restored message's run.
    public const string HubOperator = "hub";

    public static int ByteLength(string text)
    {
        return Encoding.UTF8.GetByteCount(text);
    }

    public static string Prefix(bool drill)
    {
        return drill ? DrillPrefix : "";
    }

    // The text as transmitted and stored: the prefix, then the body with surrounding whitespace
    // removed. Refuses an empty body (400 invalid_body at /text) and more than MaxBytes in total,
    // the prefix included (400 text_too_long with the count).
    public static string Text(string body, bool drill)
    {
        var trimmed = body.Trim();
        if (trimmed.Length == 0)
        {
            throw new RadioRefusedException(400, RadioErrorCodes.InvalidBody, "The text is empty.", new JsonObject { ["pointer"] = "/text" });
        }
        var text = Prefix(drill) + trimmed;
        var bytes = ByteLength(text);
        if (bytes > MaxBytes)
        {
            throw new RadioRefusedException(
                400,
                RadioErrorCodes.TextTooLong,
                drill
                    ? $"The text is {bytes} bytes of UTF-8 with the drill prefix; a MeshCore message holds {MaxBytes}."
                    : $"The text is {bytes} bytes of UTF-8; a MeshCore message holds {MaxBytes}.",
                new JsonObject { ["bytes"] = bytes, ["max"] = MaxBytes });
        }
        return text;
    }

    // The common head of every entry the hub creates; AppendHubEntry adds id, deviceId and
    // deviceSeq in the store's transaction.
    private static JsonObject Draft(string incidentId, DateTimeOffset at, string clockTrust, string operatorName, string type)
    {
        return new JsonObject
        {
            ["incidentId"] = incidentId,
            ["timestamp"] = Timestamps.Wire(at),
            ["clockTrust"] = clockTrust,
            ["operator"] = operatorName,
            ["type"] = type,
        };
    }

    // A mesh message_out: the text already composed, the batchId of a send-to-all, the
    // message_in a reply answers, the points the operator was in.
    public static JsonObject MessageOut(string incidentId, DateTimeOffset at, string clockTrust, string operatorName, string counterpartyId, string text, string? batchId, string? refersTo, IReadOnlyList<string>? pointIds)
    {
        var draft = Draft(incidentId, at, clockTrust, operatorName, EntryTypes.MessageOut);
        draft["transport"] = Journal.Transports.Mesh;
        draft["counterpartyId"] = counterpartyId;
        draft["text"] = text;
        if (batchId is not null)
        {
            draft["batchId"] = batchId;
        }
        if (refersTo is not null)
        {
            draft["refersTo"] = refersTo;
        }
        if (pointIds is { Count: > 0 })
        {
            draft["pointIds"] = new JsonArray(pointIds.Select(id => (JsonNode)id).ToArray());
        }
        return draft;
    }

    // The one way a message's status moves: a status_change referring to it, `text` the
    // radio's detail or the operator's reason.
    public static JsonObject StatusChange(Entry message, DateTimeOffset at, string clockTrust, string operatorName, string newStatus, string? text)
    {
        var draft = Draft(message.IncidentId, at, clockTrust, operatorName, EntryTypes.StatusChange);
        draft["refersTo"] = message.Id;
        draft["newStatus"] = newStatus;
        if (text is not null)
        {
            draft["text"] = text;
        }
        return draft;
    }

    // An incoming mesh message as received, with its dedupe key and the sender's current
    // assignments as its tags (P4-14, Derive/Assignments.cs; absent when there are none).
    public static JsonObject MessageIn(string incidentId, DateTimeOffset at, string clockTrust, string counterpartyId, string text, string dedupeKey, IReadOnlyList<string>? pointIds)
    {
        var draft = Draft(incidentId, at, clockTrust, HubOperator, EntryTypes.MessageIn);
        draft["transport"] = Journal.Transports.Mesh;
        draft["counterpartyId"] = counterpartyId;
        draft["text"] = text;
        draft["dedupeKey"] = dedupeKey;
        if (pointIds is { Count: > 0 })
        {
            draft["pointIds"] = new JsonArray(pointIds.Select(id => (JsonNode)id).ToArray());
        }
        return draft;
    }

    // The register entry for a sender nobody has registered (P0-06): the key, origin private,
    // a label for the staff to rename.
    public static JsonObject UnknownRegisterEntry(string publicKey, string prefix, DateTimeOffset at, string hubId)
    {
        return new JsonObject
        {
            ["id"] = Ulids.New(),
            ["publicKey"] = publicKey,
            ["label"] = $"unknown {prefix}",
            ["origin"] = "private",
            ["createdAt"] = Timestamps.Wire(at),
            ["createdOnDevice"] = hubId,
            ["updatedAt"] = Timestamps.Wire(at),
        };
    }

    // The dedupe key of an incoming mesh message, exactly as journal.schema.json describes it:
    // lowercase hex SHA-256 of "<sender public key hex>:<sender timestamp as decimal epoch
    // seconds>:<text as received>". Nothing is trimmed or normalised.
    public static string DedupeKey(string senderPublicKey, uint senderTimestamp, string text)
    {
        var input = senderPublicKey + ":" + senderTimestamp.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + text;
        return Hex.ToHex(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    // The texts the hub writes on the radio's status changes (English; the hub has no UI
    // language — P1-01's follow-up on language-independent journal text, decided here).
    public static class Texts
    {
        public static string Attempt(int attempt, int max)
        {
            return $"attempt {attempt}/{max}";
        }

        public static string RoundTrip(uint ms)
        {
            return $"round trip {ms} ms";
        }

        public static string NoAck(int attempts)
        {
            return attempts == 1 ? "no receipt after 1 attempt" : $"no receipt after {attempts} attempts";
        }

        public static string CompanionError(byte? code)
        {
            return code is null ? "companion error" : $"companion error {code}";
        }

        public static string SendFailed(string reason)
        {
            return $"send failed: {reason}";
        }

        public const string NoRadio = "no radio connected";
        // A transmission the hub's stop cut short: the radio had the payload, no receipt was
        // seen before the hub went down (P5-04).
        public const string HubStopped = "hub stopped";
        public const string RecipientHasNoRadio = "recipient has no radio";
        public const string ContactNotLoadable = "contact not loadable: the companion's contact table is full";
    }
}
