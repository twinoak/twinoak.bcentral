using System.Text.Json.Nodes;

namespace BCentral.Hub.Core.Journal;

// A journal entry read for the derivations: the schema's fields as properties over the JSON
// object, which stays the thing that is stored and served. Built from an object that has
// passed the schema (the store validates before it inserts), so the required fields are there.
public sealed class Entry
{
    private Entry(JsonObject json)
    {
        Json = json;
        Id = Fields.RequireString(json, "id");
        IncidentId = Fields.RequireString(json, "incidentId");
        DeviceId = Fields.RequireString(json, "deviceId");
        DeviceSeq = Fields.RequireInteger(json, "deviceSeq");
        TimestampText = Fields.RequireString(json, "timestamp");
        Timestamp = Timestamps.Parse(TimestampText);
        ClockTrust = Fields.RequireString(json, "clockTrust");
        Operator = Fields.RequireString(json, "operator");
        Type = Fields.RequireString(json, "type");
        Transport = Fields.String(json, "transport");
        CounterpartyId = Fields.String(json, "counterpartyId");
        BatchId = Fields.String(json, "batchId");
        Text = Fields.String(json, "text");
        RefersTo = Fields.String(json, "refersTo");
        NewStatus = Fields.String(json, "newStatus");
        DedupeKey = Fields.String(json, "dedupeKey");
        PointIds = Fields.Strings(json, "pointIds");
        Assigned = Fields.Boolean(json, "assigned");
    }

    public JsonObject Json { get; }
    public string Id { get; }
    public string IncidentId { get; }
    public string DeviceId { get; }
    public long DeviceSeq { get; }
    public string TimestampText { get; }
    public DateTimeOffset Timestamp { get; }
    public string ClockTrust { get; }
    public string Operator { get; }
    public string Type { get; }
    public string? Transport { get; }
    public string? CounterpartyId { get; }
    public string? BatchId { get; }
    public string? Text { get; }
    public string? RefersTo { get; }
    public string? NewStatus { get; }
    public string? DedupeKey { get; }

    // The points the entry is tagged with (P4-14); empty when untagged, which is normal.
    public IReadOnlyList<string> PointIds { get; }

    // assignment only: true = assigned to the point (RefersTo) from this entry on, false = released.
    public bool? Assigned { get; }

    public static Entry From(JsonObject json)
    {
        return new Entry(json);
    }

    public static IReadOnlyList<Entry> From(IEnumerable<JsonObject> objects)
    {
        return objects.Select(From).ToList();
    }
}
