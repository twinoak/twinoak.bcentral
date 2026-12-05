using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BCentral.Hub.Http;

namespace BCentral.Hub.Contract;

// With BCENTRAL_CHECK_RESPONSES=1 (the tests), every JSON answer of a contract route is validated
// against the shape its ContractOperation declares for that status; a mismatch, or a status the
// route did not declare, becomes a 500 contract_violation that names the problem — so a DTO that
// drifts from the contract fails the test that produced it. Event streams are not buffered.
public static class ResponseCheck
{
    public static void Use(WebApplication app, OpenApiContract contract)
    {
        app.Use(async (context, next) =>
        {
            var operation = context.GetEndpoint()?.Metadata.GetMetadata<ContractOperation>();
            if (operation is null || operation.Responses.TryGetValue(200, out var ok) && ok == "EventStreamMessage")
            {
                await next(context);
                return;
            }
            var original = context.Response.Body;
            using var buffer = new MemoryStream();
            context.Response.Body = buffer;
            try
            {
                await next(context);
                var status = context.Response.StatusCode;
                var problem = Problem(contract, operation, status, buffer, context.Response.ContentType);
                if (problem is not null)
                {
                    buffer.SetLength(0);
                    context.Response.Headers.ContentLength = null;
                    context.Response.StatusCode = 500;
                    context.Response.ContentType = "application/json; charset=utf-8";
                    var body = new ErrorResult(500, ErrorCodes.ContractViolation, problem).Body();
                    buffer.Write(Encoding.UTF8.GetBytes(Core.Journal.Fields.Serialize(body)));
                }
                buffer.Position = 0;
                await buffer.CopyToAsync(original, context.RequestAborted);
            }
            finally
            {
                context.Response.Body = original;
            }
        });
    }

    private static string? Problem(OpenApiContract contract, ContractOperation operation, int status, MemoryStream buffer, string? contentType)
    {
        var text = Encoding.UTF8.GetString(buffer.ToArray());
        if (!operation.Responses.TryGetValue(status, out var shape))
        {
            // An error the route did not list is still the one error body.
            if (status >= 400 && IsErrorBody(contract, text))
            {
                return null;
            }
            return $"{operation.OperationId} answered {status}, which it does not declare";
        }
        if (shape is null)
        {
            return text.Length == 0 ? null : $"{operation.OperationId} answered {status} with a body where none is declared";
        }
        if (contentType is null || !contentType.StartsWith("application/json", StringComparison.Ordinal))
        {
            return $"{operation.OperationId} answered {status} without JSON ({contentType})";
        }
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (JsonException error)
        {
            return $"{operation.OperationId} answered {status} with invalid JSON: {error.Message}";
        }
        var failure = contract.Check(shape, node);
        return failure is null ? null : $"{operation.OperationId} answered {status} with a body that is not {shape} at '{failure.Pointer}': {failure.Message}";
    }

    private static bool IsErrorBody(OpenApiContract contract, string text)
    {
        try
        {
            return contract.Check("Error", JsonNode.Parse(text)) is null;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
