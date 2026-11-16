using System.Text.RegularExpressions;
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

    public RateCard? RateCard { get; set; }

    public int? MaxInstancesPerFinding { get; set; }

    /// <summary>Checks everything that does not need the network. Returns null when the request is acceptable, otherwise the first problem.</summary>
    public string? Validate(ApiOptions options)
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

        return RateCard is null ? null : ValidateRateCard(RateCard);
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
    public ScanConfig ToConfig(ApiOptions options)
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
                TimeoutMs = options.PageTimeoutMs,
            },
        };

        // A page without a name still needs one to be told apart in the report and in the manual review.
        for (var index = 0; index < config.Pages.Count; index++)
        {
            if (string.IsNullOrWhiteSpace(config.Pages[index].Name))
            {
                config.Pages[index].Name = $"Page {index + 1}";
            }
        }

        if (Tags is not null)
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

        return config;
    }
}
