using System.Text.RegularExpressions;
using A11y.Core.Analysis;
using A11y.Core.Estimation;
using A11y.Core.Models;

namespace A11y.Api;

/// <summary>
/// What a client may ask for. It has no browser setting on purpose: which browser runs, and from which path, is decided by the operator,
/// because a client that could name an executable could run programs on the server.
/// </summary>
public sealed class ScanRequest
{
    private static readonly Regex TagPattern = new(@"^[a-z0-9][a-z0-9.\-]{0,40}$", RegexOptions.Compiled);

    public string? Name { get; set; }

    public List<PageSpec>? Pages { get; set; }

    public List<string>? Tags { get; set; }

    /// <summary>
    /// The WCAG version and level to check, for example 2.2 and AA (the default when nothing is said). The rules of that target are run, and
    /// any "tags" are added on top (for example best-practice). Without a target, "tags" is the whole selection, as before.
    /// </summary>
    public TargetRequest? Target { get; set; }

    public RateCard? RateCard { get; set; }

    public int? MaxInstancesPerFinding { get; set; }

    /// <summary>When present, the scan also follows the links of the pages it scans and scans what it finds on the same site.</summary>
    public CrawlRequest? Crawl { get; set; }

    /// <summary>
    /// The name of a saved session (see GET /api/profiles): the scan runs with the sign-in the operator made by hand, so it can see pages that
    /// need an account. Such a scan is limited on purpose (the scanner changes nothing, but the application may react to every page load): only the pages listed, no crawl, no clicks or typing, only on the hosts of the profile,
    /// and the text of the pages is taken out of the report.
    /// </summary>
    public string? Profile { get; set; }

    /// <summary>Checks everything that does not need the network. Returns null when the request is acceptable, otherwise the first problem.</summary>
    public string? Validate(ApiOptions options, SessionProfiles? profiles = null)
    {
        if (Pages is null || Pages.Count == 0)
        {
            return "The request needs at least one page.";
        }

        if (Pages.Count > options.MaxPages)
        {
            return $"A scan can have at most {options.MaxPages} pages.";
        }

        if (Name is { Length: > 100 })
        {
            return "The name is too long (100 characters at most).";
        }

        foreach (var page in Pages)
        {
            if (string.IsNullOrWhiteSpace(page.Url))
            {
                return $"The page '{page.Name}' has no url.";
            }

            if (page.Url.Length > 2000 || page.Name.Length > 100)
            {
                return "A page name or url is too long.";
            }

            if (page.Steps.Count > options.MaxStepsPerPage)
            {
                return $"A page can have at most {options.MaxStepsPerPage} steps.";
            }

            foreach (var step in page.Steps)
            {
                if (step.Selector.Length > 500 || (step.Value?.Length ?? 0) > 500)
                {
                    return "A step selector or value is too long (500 characters at most).";
                }

                try
                {
                    step.Validate(page.Name);
                }
                catch (InvalidOperationException error)
                {
                    return error.Message;
                }
            }
        }

        if (Tags is not null && (Tags.Count == 0 || Tags.Count > 10 || Tags.Any(tag => !TagPattern.IsMatch(tag))))
        {
            return "Tags must be between 1 and 10 names made of lowercase letters, digits, dots and dashes.";
        }

        if (MaxInstancesPerFinding is < 1 or > 50)
        {
            return "maxInstancesPerFinding must be between 1 and 50.";
        }

        if (Target is not null)
        {
            var targetProblem = WcagTarget.Check(Target.Version, Target.Level);
            if (targetProblem is not null)
            {
                return "target: " + targetProblem;
            }
        }

        var crawlProblem = Crawl?.Validate(options, Pages.Count);
        if (crawlProblem is not null)
        {
            return crawlProblem;
        }

        var profileProblem = ValidateProfile(options, profiles);
        if (profileProblem is not null)
        {
            return profileProblem;
        }

        return RateCard is null ? null : ValidateRateCard(RateCard);
    }

    // A signed-in scan acts with the identity of a real person on a real application, so the request is held to what cannot change anything there.
    private string? ValidateProfile(ApiOptions options, SessionProfiles? profiles)
    {
        if (Profile is null)
        {
            return null;
        }

        if (profiles is null || !profiles.Enabled)
        {
            return "Saved sessions are not enabled on this service.";
        }

        var profile = profiles.Find(Profile);
        if (profile is null)
        {
            return "There is no saved session with that name.";
        }

        if (Crawl is not null)
        {
            return "A scan with a saved session only scans the pages that are listed: it does not follow links.";
        }

        if (Pages!.Count > options.MaxProfilePages)
        {
            return $"A scan with a saved session can have at most {options.MaxProfilePages} pages.";
        }

        foreach (var page in Pages)
        {
            if (page.Steps.Any(step => !step.Action.Equals("waitFor", StringComparison.OrdinalIgnoreCase)))
            {
                return $"Page '{page.Name}': a scan with a saved session only allows waitFor steps. It never clicks or types in a real account.";
            }

            if (page.Url.Contains("${", StringComparison.Ordinal) || page.Steps.Any(step => step.Selector.Contains("${", StringComparison.Ordinal)))
            {
                return $"Page '{page.Name}': a scan with a saved session cannot use ${{NAME}} in addresses or selectors.";
            }

            if (!Uri.TryCreate(page.Url, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https") || address.UserInfo.Length > 0)
            {
                return $"Page '{page.Name}': a scan with a saved session needs a full http or https address without a user name.";
            }

            if (address.Scheme == "http" && !options.AllowPrivateNetworks)
            {
                return $"Page '{page.Name}': a scan with a saved session needs an https address.";
            }

            if (!profile.AllowedHosts.Contains(address.IdnHost.ToLowerInvariant()))
            {
                return $"Page '{page.Name}' is not on a host of this saved session. The hosts of the session are: {string.Join(", ", profile.AllowedHosts)}.";
            }
        }

        return null;
    }

    /// <summary>The WCAG version ("2.0", "2.1" or "2.2") and level ("A", "AA" or "AAA") to check.</summary>
    public sealed class TargetRequest
    {
        public string? Version { get; set; }

        public string? Level { get; set; }
    }

    /// <summary>What a client may say about following links. The rules that protect the scanned site are not here: they are always on.</summary>
    public sealed class CrawlRequest
    {
        /// <summary>Most pages in total, counting the ones listed. Default: 20, or the service's limit if that is lower.</summary>
        public int? MaxPages { get; set; }

        /// <summary>How many links away from a listed page. Default 2.</summary>
        public int? MaxDepth { get; set; }

        /// <summary>How many pages of the same kind to scan. Default 2.</summary>
        public int? MaxPagesPerTemplate { get; set; }

        /// <summary>Paths not to follow, as beginnings such as "/admin".</summary>
        public List<string>? ExcludePaths { get; set; }

        /// <summary>Follow only the links inside the folder of each listed page. Default false: anywhere on the same site.</summary>
        public bool? StayInFolder { get; set; }

        public string? Validate(ApiOptions options, int listedPages)
        {
            if (MaxPages is { } pages && (pages < Math.Max(listedPages, 1) || pages > options.MaxCrawlPages))
            {
                return $"crawl.maxPages must be between {Math.Max(listedPages, 1)} (the pages listed) and {options.MaxCrawlPages}.";
            }

            if (MaxDepth is < 1 or > 4)
            {
                return "crawl.maxDepth must be between 1 and 4.";
            }

            if (MaxPagesPerTemplate is < 1 or > 10)
            {
                return "crawl.maxPagesPerTemplate must be between 1 and 10.";
            }

            if (ExcludePaths is { } excluded
                && (excluded.Count > 20 || excluded.Any(path => path.Length is 0 or > 200 || !path.StartsWith('/'))))
            {
                return "crawl.excludePaths can have 20 paths at most, each starting with / and up to 200 characters.";
            }

            return null;
        }

        public CrawlSpec ToSpec(ApiOptions options, int listedPages) => new()
        {
            MaxPages = MaxPages ?? Math.Max(listedPages, Math.Min(20, options.MaxCrawlPages)),
            MaxDepth = MaxDepth ?? 2,
            MaxPagesPerTemplate = MaxPagesPerTemplate ?? 2,
            ExcludePaths = ExcludePaths ?? new List<string>(),
            StayInFolder = StayInFolder ?? false,
            // Stop starting pages a little before the service's own limit, so a long crawl ends with what it has instead of losing everything.
            TimeBudgetSeconds = Math.Max(options.MaxScanSeconds - 60, 30),
        };
    }

    private static string? ValidateRateCard(RateCard card)
    {
        if (card.HourlyRate is < 0 or > 10000
            || card.ContingencyPercent is < 0 or > 500
            || card.RetestFraction is < 0 or > 5
            || card.InstanceCap is < 1 or > 1000
            || card.ManualReviewHoursPerFlow is < 0 or > 100)
        {
            return "A rate card value is out of range.";
        }

        var efforts = card.ByImpact.Values.Concat(card.ByRule.Values).ToList();
        if (card.ByImpact.Count > 10 || card.ByRule.Count > 200 || efforts.Any(e => e.BaseHours is < 0 or > 1000 || e.PerInstanceHours is < 0 or > 1000))
        {
            return "A rate card effort is out of range.";
        }

        return card.Currency.Length is < 1 or > 8 ? "The currency is not valid." : null;
    }

    /// <summary>Builds the configuration to run. Browser, delay and timeouts come from the operator, never from the request.</summary>
    public ScanConfig ToConfig(ApiOptions options, SessionProfiles? profiles = null)
    {
        var config = new ScanConfig
        {
            Name = string.IsNullOrWhiteSpace(Name) ? "Accessibility scan" : Name.Trim(),
            Pages = Pages!,
            DelayMs = options.DelayMs,
            Browser = new BrowserSpec
            {
                Channel = options.BrowserChannel,
                ExecutablePath = options.BrowserExecutablePath,
                Headless = true,
                HiddenDesktop = options.HiddenDesktop,
                TimeoutMs = options.PageTimeoutMs,
                UserAgentSuffix = options.UserAgentSuffix,
            },
            Crawl = Crawl?.ToSpec(options, Pages!.Count),
        };

        // A page without a name still needs one to be told apart in the report and in the manual review.
        for (var index = 0; index < config.Pages.Count; index++)
        {
            if (string.IsNullOrWhiteSpace(config.Pages[index].Name))
            {
                config.Pages[index].Name = $"Page {index + 1}";
            }
        }

        if (Target is not null)
        {
            var target = WcagTarget.Create(Target.Version!, Target.Level!);
            config.Target = target;
            config.Tags = target.Tags.Concat(Tags ?? new List<string>()).Distinct(StringComparer.Ordinal).ToList();
        }
        else if (Tags is not null)
        {
            config.Tags = Tags;
        }

        if (RateCard is not null)
        {
            config.RateCard = RateCard;
        }

        if (MaxInstancesPerFinding is not null)
        {
            config.MaxInstancesPerFinding = MaxInstancesPerFinding.Value;
        }

        if (Profile is not null)
        {
            // The scan must never quietly become an anonymous one, or one that keeps the text of a signed-in page.
            var profile = profiles?.Find(Profile) ?? throw new UserFacingException("There is no saved session with that name.");
            config.Browser.ProfileDir = profile.BrowserFolder;
            config.Browser.AllowedFinalHosts = profile.AllowedHosts.ToList();
            config.Browser.Redact = true;
            config.DelayMs = Math.Max(config.DelayMs, options.ProfileDelayMs);
        }

        return config;
    }
}
