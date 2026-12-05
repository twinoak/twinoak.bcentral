namespace BCentral.Hub.Core.Journal;

// The words of contract/journal.schema.json, spelled once. Code compares against these, never
// against a literal, so a misspelling is a compile error and a grep for a word finds every use.

public static class EntryTypes
{
    public const string MessageOut = "message_out";
    public const string MessageIn = "message_in";
    public const string Note = "note";
    public const string StatusChange = "status_change";
    public const string Correction = "correction";
    public const string Point = "point";
    public const string Assignment = "assignment";
}

public static class Transports
{
    public const string Mesh = "mesh";
    public const string Phone = "phone";
    public const string Courier = "courier";
    public const string Verbal = "verbal";
}

// The derived status of a mesh message_out (text-protocol.md v2): pending → sent → delivered
// (final) or given_up; closed / reopened belong to incidents and points.
public static class Statuses
{
    public const string Pending = "pending";
    public const string Sent = "sent";
    public const string Delivered = "delivered";
    public const string GivenUp = "given_up";
    public const string Closed = "closed";
    public const string Reopened = "reopened";
}

public static class ClockTrusts
{
    public const string Ntp = "ntp";
    public const string Manual = "manual";
    public const string Unknown = "unknown";
}

public static class Envelopes
{
    public const string Format = "bcentral-journal";
    public const int Version = 1;
}
