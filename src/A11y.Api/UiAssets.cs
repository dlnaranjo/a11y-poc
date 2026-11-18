using System.Reflection;

namespace A11y.Api;

/// <summary>
/// The web interface: plain HTML, CSS and JavaScript files embedded in this assembly and served from memory, with no third-party code.
/// Pages are server-independent static files; they talk to the API of the same origin.
/// </summary>
public static class UiAssets
{
    // Scripts and styles only from this same origin: no inline script, no remote code. The pages cannot be framed.
    private const string Csp =
        "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";

    private static readonly Dictionary<string, (byte[] Bytes, string ContentType)> Files = Load();

    public static void Map(WebApplication app)
    {
        app.MapGet("/", (HttpContext http) => Serve(http, "index.html"));
        app.MapGet("/scan", (HttpContext http) => Serve(http, "scan.html"));
        app.MapGet("/manual", (HttpContext http) => Serve(http, "manual.html"));
        app.MapGet("/guide", (HttpContext http) => Serve(http, "guide.html"));
        app.MapGet("/ui/{file}", (string file, HttpContext http) => Serve(http, file));
    }

    public static IReadOnlyCollection<string> Names => Files.Keys;

    private static IResult Serve(HttpContext http, string name)
    {
        if (!Files.TryGetValue(name, out var asset))
        {
            return Results.NotFound();
        }

        http.Response.Headers.ContentSecurityPolicy = Csp;
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        http.Response.Headers["X-Frame-Options"] = "DENY";
        http.Response.Headers.CacheControl = "no-cache";
        return Results.Bytes(asset.Bytes, asset.ContentType);
    }

    private static Dictionary<string, (byte[], string)> Load()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var files = new Dictionary<string, (byte[], string)>(StringComparer.Ordinal);
        foreach (var resource in assembly.GetManifestResourceNames().Where(name => name.StartsWith("ui/", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            var name = resource["ui/".Length..];
            files[name] = (memory.ToArray(), ContentTypeOf(name));
        }

        return files;
    }

    private static string ContentTypeOf(string name) => Path.GetExtension(name) switch
    {
        ".html" => "text/html; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        _ => "application/octet-stream",
    };
}
