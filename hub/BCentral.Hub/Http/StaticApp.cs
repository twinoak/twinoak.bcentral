using BCentral.Hub.Core.Config;
using Microsoft.Extensions.FileProviders;

namespace BCentral.Hub.Http;

// Serves the app: the Vite build from BCENTRAL_APP (/app in the image; app/dist of the checkout
// for `dotnet run`), hashed assets immutable for a year, the entry and the service worker never
// cached, and a SPA fallback for every GET that is not an API route and not a file. The entry
// carries the hub's mode as <meta name="bcentral-mode"> so the same build is the portal in setup
// mode (P4-10 reads it).
public static class StaticApp
{
    private static readonly string[] ApiPrefixes = ["/auth", "/sync", "/events", "/radio", "/peers", "/box", "/admin", "/healthz", "/version", "/.well-known", "/openapi.json"];

    public static string? Locate(HubOptions options)
    {
        if (options.App is not null)
        {
            return Directory.Exists(options.App) ? Path.GetFullPath(options.App) : throw new DirectoryNotFoundException($"BCENTRAL_APP {options.App} does not exist");
        }
        if (Directory.Exists("/app") && File.Exists("/app/index.html"))
        {
            return "/app";
        }
        // The checkout: contract/ sits next to app/.
        try
        {
            var contract = ContractLocator.Resolve(options.Contract);
            var dist = Path.Combine(Path.GetDirectoryName(contract)!, "app", "dist");
            return File.Exists(Path.Combine(dist, "index.html")) ? dist : null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    public static void UseFiles(WebApplication app, HubOptions options, string directory)
    {
        var provider = new PhysicalFileProvider(directory);
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = provider,
            ServeUnknownFileTypes = false,
            OnPrepareResponse = context =>
            {
                var path = context.Context.Request.Path.Value ?? "";
                context.Context.Response.Headers.CacheControl = path.StartsWith("/assets/", StringComparison.Ordinal)
                    ? "public, max-age=31536000, immutable"
                    : "no-cache";
            },
        });
    }

    public static void MapFallback(WebApplication app, HubOptions options, string? directory)
    {
        var entry = directory is null ? null : Entry(Path.Combine(directory, "index.html"), options.Mode);
        app.MapFallback(async context =>
        {
            var path = context.Request.Path.Value ?? "/";
            var isApi = ApiPrefixes.Any(p => path.Equals(p, StringComparison.Ordinal) || path.StartsWith(p + "/", StringComparison.Ordinal));
            var isFile = Path.HasExtension(path);
            if (isApi || isFile || !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) || entry is null)
            {
                await Errors.NotFound().ExecuteAsync(context);
                return;
            }
            context.Response.StatusCode = 200;
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Headers.CacheControl = "no-cache";
            await context.Response.WriteAsync(entry, context.RequestAborted);
        });
    }

    // index.html with the mode tag after <head>.
    public static string Entry(string indexPath, string mode)
    {
        var html = File.ReadAllText(indexPath);
        var tag = $"<meta name=\"bcentral-mode\" content=\"{mode}\" />";
        var head = html.IndexOf("<head>", StringComparison.OrdinalIgnoreCase);
        return head < 0 ? tag + html : html.Insert(head + "<head>".Length, tag);
    }
}
