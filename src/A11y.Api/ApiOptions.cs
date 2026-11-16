using System.Security.Cryptography;

namespace A11y.Api;

/// <summary>Everything the operator of the service decides. Nothing here can be set by a client of the API.</summary>
public sealed class ApiOptions
{
    /// <summary>Clients send it in the X-Api-Key header. The service refuses to start without one.</summary>
    public string ApiKey { get; set; } = "";

    public string DataDir { get; set; } = "data";

    /// <summary>
    /// When false (the default) a scan of an address inside a private network, a loopback or a link-local address (cloud metadata) is refused.
    /// Turn it on only for tests or for scanning your own internal sites on purpose.
    /// </summary>
    public bool AllowPrivateNetworks { get; set; }

    /// <summary>Browser to drive: "msedge", "chrome" or empty for any installed. Chosen by the operator, never by a request.</summary>
    public string BrowserChannel { get; set; } = "";

    public string? BrowserExecutablePath { get; set; }

    public int MaxPages { get; set; } = 20;

    public int MaxStepsPerPage { get; set; } = 20;

    /// <summary>Scans waiting for their turn. One more is refused with 429.</summary>
    public int QueueCapacity { get; set; } = 50;

    public int MaxBodyBytes { get; set; } = 1_000_000;

    public int PageTimeoutMs { get; set; } = 30000;

    public int DelayMs { get; set; } = 500;

    /// <summary>A scan that takes longer than this is stopped and marked as failed.</summary>
    public int MaxScanSeconds { get; set; } = 600;

    /// <summary>Finished scans kept (in memory and on disk). When a new scan is asked for, the oldest finished ones beyond this are deleted.</summary>
    public int MaxStoredScans { get; set; } = 200;

    public static ApiOptions FromEnvironment()
    {
        var options = new ApiOptions
        {
            ApiKey = Environment.GetEnvironmentVariable("A11Y_API_KEY") ?? "",
            DataDir = Environment.GetEnvironmentVariable("A11Y_DATA_DIR") ?? "data",
            AllowPrivateNetworks = string.Equals(Environment.GetEnvironmentVariable("A11Y_ALLOW_PRIVATE_NETWORKS"), "true", StringComparison.OrdinalIgnoreCase),
            BrowserChannel = Environment.GetEnvironmentVariable("A11Y_BROWSER_CHANNEL") ?? "",
            BrowserExecutablePath = Environment.GetEnvironmentVariable("A11Y_BROWSER_PATH"),
        };
        return options;
    }

    /// <summary>A temporary key for a run where the operator set none. It lives only in this process.</summary>
    public static string NewTemporaryKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
}
