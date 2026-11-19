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

    /// <summary>
    /// Windows only. Run the scanner browser on a desktop of its own so its windows never reach the desktop of the person using the machine (they are
    /// not in Alt+Tab and a screen reader does not follow them). On by default; set A11Y_HIDDEN_DESKTOP=false only to watch the browser work.
    /// </summary>
    public bool HiddenDesktop { get; set; } = true;

    /// <summary>
    /// The folder that holds the saved sessions (browser profiles where the operator signed in by hand, see scripts/sign-in.ps1). Empty turns the
    /// feature off. Keep it outside the repository and outside DataDir: it holds cookies that are as good as a password.
    /// </summary>
    public string? ProfilesDir { get; set; }

    /// <summary>Hosts a saved session must never be used on, for example production. A host here is ignored even when a profile lists it.</summary>
    public List<string> BlockedHosts { get; set; } = new();

    /// <summary>Most pages a scan with a saved session may have. They are the pages of a real account, so the number is kept small.</summary>
    public int MaxProfilePages { get; set; } = 10;

    /// <summary>Pause between the pages of a scan with a saved session, at least. Gentle on purpose: it is a real account on a real application.</summary>
    public int ProfileDelayMs { get; set; } = 2000;

    public int MaxPages { get; set; } = 20;

    /// <summary>Most pages a scan may have when it follows links. The pages the client listed count in it.</summary>
    public int MaxCrawlPages { get; set; } = 30;

    /// <summary>
    /// Added to the browser's user agent in every request the scanner makes, so the scanned site can see who is visiting. Put contact details in it
    /// (for example "A11yPoc/0.1 (+mailto:audits@your-company.example)") before scanning sites that are not yours.
    /// </summary>
    public string UserAgentSuffix { get; set; } = "A11yPoc/0.1";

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
            HiddenDesktop = !string.Equals(Environment.GetEnvironmentVariable("A11Y_HIDDEN_DESKTOP"), "false", StringComparison.OrdinalIgnoreCase),
        };

        if (Environment.GetEnvironmentVariable("A11Y_USER_AGENT_SUFFIX") is { Length: > 0 } suffix)
        {
            options.UserAgentSuffix = suffix;
        }

        options.ProfilesDir = Environment.GetEnvironmentVariable("A11Y_PROFILES_DIR");
        if (Environment.GetEnvironmentVariable("A11Y_BLOCKED_HOSTS") is { Length: > 0 } blocked)
        {
            options.BlockedHosts = blocked.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        }

        return options;
    }

    /// <summary>A temporary key for a run where the operator set none. It lives only in this process.</summary>
    public static string NewTemporaryKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
}
