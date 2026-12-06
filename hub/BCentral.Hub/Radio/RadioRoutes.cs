using System.Text.Json.Nodes;
using BCentral.Hub.Auth;
using BCentral.Hub.Contract;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Core.Radio;
using BCentral.Hub.Core.Store;
using BCentral.Hub.Http;

namespace BCentral.Hub.Radio;

// /radio/*: the companion's state and contacts, send, send-all, retry, cancel and give-up
// (sync-api.openapi.yaml, radio). A staff or admin session; on a hub without a radio every route
// answers 503 no_radio_here with the url of the box that has one. The logic is Core's
// RadioService; this file reads the bodies, maps its refusals to the one error body and writes
// the contract's shapes.
public static class RadioRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/radio/state", State)
            .Operation("getRadioState", [(200, "RadioState"), (401, "Error"), (503, "Error")]);
        app.MapGet("/radio/contacts", Contacts)
            .Operation("getRadioContacts", [(200, "CompanionContact[]"), (401, "Error"), (503, "Error")]);
        app.MapPost("/radio/send", Send)
            .Operation("sendMessage", [(201, "journal:journalEntry"), (400, "Error"), (401, "Error"), (403, "Error"), (404, "Error"), (409, "Error"), (429, "Error"), (503, "Error")], body: "SendRequest");
        app.MapPost("/radio/send-all", SendAll)
            .Operation("sendToAll", [(201, "SendAllResponse"), (400, "Error"), (401, "Error"), (403, "Error"), (404, "Error"), (409, "Error"), (429, "Error"), (503, "Error")], body: "SendAllRequest");
        app.MapPost("/radio/retry", Retry)
            .Operation("retryMessage", [(200, "QueueState"), (401, "Error"), (403, "Error"), (404, "Error"), (409, "Error"), (503, "Error")], body: "MessageAction");
        app.MapPost("/radio/cancel", Cancel)
            .Operation("cancelMessage", [(200, "QueueState"), (401, "Error"), (403, "Error"), (404, "Error"), (409, "Error"), (503, "Error")], body: "MessageAction");
        app.MapPost("/radio/give-up", GiveUp)
            .Operation("giveUpMessage", [(201, "journal:journalEntry"), (400, "Error"), (401, "Error"), (403, "Error"), (404, "Error"), (409, "Error"), (503, "Error")], body: "GiveUpRequest");
    }

    // The session, then the radio: a staff or admin session first (as the contract orders the
    // answers), then 503 when this hub has no radio — and the radio is the home association's:
    // a session of another tenant on the same hub has no radio here either (P4-17; without the
    // rule a device of a second association could transmit, and write radio facts, in the home
    // association's journal).
    private static (Session? Session, IResult? Error) Admit(HttpContext context, RadioService radio, SqliteStore store)
    {
        var (session, error) = Guard.StaffOrAdmin(context);
        if (error is not null)
        {
            return (null, error);
        }
        if (session!.AssociationId != radio.Journal.AssociationId)
        {
            return (null, Errors.NoRadioHere(null));
        }
        if (!radio.HasRadio)
        {
            var box = store.Peers(session!.AssociationId).FirstOrDefault(p => Fields.String(p, "role") == HubOptions.RoleBox);
            return (null, Errors.NoRadioHere(box is null ? null : Fields.RequireString(box, "url")));
        }
        return (session, null);
    }

    private static IResult State(HttpContext context, RadioService radio, SqliteStore store)
    {
        var (_, error) = Admit(context, radio, store);
        return error ?? Wire.Ok(radio.State());
    }

    private static IResult Contacts(HttpContext context, RadioService radio, SqliteStore store)
    {
        var (_, error) = Admit(context, radio, store);
        return error ?? Wire.Ok(radio.ContactsJson());
    }

    private static async Task<IResult> Send(HttpContext context, RadioService radio, SqliteStore store)
    {
        var (_, error) = Admit(context, radio, store);
        if (error is not null)
        {
            return error;
        }
        var (body, bodyError) = await Bodies.Shaped(context, "SendRequest");
        if (bodyError is not null)
        {
            return bodyError;
        }
        var json = body!;
        var request = new SendRequest(
            Fields.RequireString(json, "incidentId"),
            Fields.RequireString(json, "counterpartyId"),
            Fields.RequireString(json, "text"),
            Fields.RequireString(json, "operator"),
            Fields.String(json, "refersTo"),
            Strings(json, "pointIds"));
        try
        {
            return Wire.Ok(await radio.SendAsync(request, context.RequestAborted), 201);
        }
        catch (RadioRefusedException refused)
        {
            return Refused(refused);
        }
    }

    private static async Task<IResult> SendAll(HttpContext context, RadioService radio, SqliteStore store)
    {
        var (_, error) = Admit(context, radio, store);
        if (error is not null)
        {
            return error;
        }
        var (body, bodyError) = await Bodies.Shaped(context, "SendAllRequest");
        if (bodyError is not null)
        {
            return bodyError;
        }
        var json = body!;
        var request = new SendAllRequest(
            Fields.RequireString(json, "incidentId"),
            Strings(json, "counterpartyIds") ?? [],
            Fields.RequireString(json, "text"),
            Fields.RequireString(json, "operator"),
            Strings(json, "pointIds"));
        try
        {
            var (batchId, messages) = await radio.SendAllAsync(request, context.RequestAborted);
            return Wire.Ok(new JsonObject
            {
                ["batchId"] = batchId,
                ["messages"] = new JsonArray(messages.Select(m => (JsonNode)m).ToArray()),
            }, 201);
        }
        catch (RadioRefusedException refused)
        {
            return Refused(refused);
        }
    }

    private static async Task<IResult> Retry(HttpContext context, RadioService radio, SqliteStore store)
    {
        var (_, error) = Admit(context, radio, store);
        if (error is not null)
        {
            return error;
        }
        var (body, bodyError) = await Bodies.Shaped(context, "MessageAction");
        if (bodyError is not null)
        {
            return bodyError;
        }
        try
        {
            var json = body!;
            return Wire.Ok(await radio.RetryAsync(Fields.RequireString(json, "messageId"), Fields.RequireString(json, "operator"), context.RequestAborted));
        }
        catch (RadioRefusedException refused)
        {
            return Refused(refused);
        }
    }

    private static async Task<IResult> Cancel(HttpContext context, RadioService radio, SqliteStore store)
    {
        var (_, error) = Admit(context, radio, store);
        if (error is not null)
        {
            return error;
        }
        var (body, bodyError) = await Bodies.Shaped(context, "MessageAction");
        if (bodyError is not null)
        {
            return bodyError;
        }
        try
        {
            return Wire.Ok(await radio.CancelAsync(Fields.RequireString(body!, "messageId"), context.RequestAborted));
        }
        catch (RadioRefusedException refused)
        {
            return Refused(refused);
        }
    }

    private static async Task<IResult> GiveUp(HttpContext context, RadioService radio, SqliteStore store)
    {
        var (_, error) = Admit(context, radio, store);
        if (error is not null)
        {
            return error;
        }
        var (body, bodyError) = await Bodies.Shaped(context, "GiveUpRequest");
        if (bodyError is not null)
        {
            return bodyError;
        }
        try
        {
            var json = body!;
            return Wire.Ok(await radio.GiveUpAsync(Fields.RequireString(json, "messageId"), Fields.RequireString(json, "text"), Fields.RequireString(json, "operator"), context.RequestAborted), 201);
        }
        catch (RadioRefusedException refused)
        {
            return Refused(refused);
        }
    }

    private static ErrorResult Refused(RadioRefusedException refused)
    {
        return new ErrorResult(refused.Status, refused.Code, refused.Message, refused.Details is null ? null : Fields.Clone(refused.Details));
    }

    private static IReadOnlyList<string>? Strings(JsonObject body, string name)
    {
        if (body[name] is not JsonArray array)
        {
            return null;
        }
        return array.Select(node => node!.GetValue<string>()).ToList();
    }
}
