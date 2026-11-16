using System.Globalization;
using A11y.Api;

// The same numbers and dates on every machine.
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;

var options = ApiOptions.FromEnvironment();
if (string.IsNullOrWhiteSpace(options.ApiKey))
{
    // A run with no key set gets a temporary one that exists only in this process, so the service is never open.
    options.ApiKey = ApiOptions.NewTemporaryKey();
    Console.WriteLine("A11Y_API_KEY is not set. This run uses a temporary key (send it in the X-Api-Key header):");
    Console.WriteLine(options.ApiKey);
}

var app = ApiHost.Create(options);
if (Environment.GetEnvironmentVariable("ASPNETCORE_URLS") is null)
{
    // Loopback only by default. To serve other machines, put it behind a reverse proxy that adds TLS.
    app.Urls.Add("http://127.0.0.1:5088");
}

app.Run();
