using System.Text.Json;
using A11y.Core.Analysis;
using A11y.Core.Estimation;
using A11y.Core.Models;

namespace A11y.Core.Manual;

/// <summary>One thing a person checks by hand with a screen reader or the keyboard.</summary>
public sealed class ManualCheck
{
    public string Id { get; set; } = "";

    public string Wcag { get; set; } = "";

    public string Question { get; set; } = "";

    /// <summary>notTested, pass, fail or notApplicable.</summary>
    public string Status { get; set; } = ManualReview.NotTested;

    public string Notes { get; set; } = "";
}

/// <summary>A problem found by hand. It counts in the estimate like any automatic finding.</summary>
public sealed class ManualFinding
{
    public string Title { get; set; } = "";

    public string Wcag { get; set; } = "";

    /// <summary>minor, moderate, serious or critical.</summary>
    public string Impact { get; set; } = "moderate";

    public string Steps { get; set; } = "";

    public string Evidence { get; set; } = "";
}

/// <summary>The manual review of one page or flow.</summary>
public sealed class ManualFlow
{
    public string Flow { get; set; } = "";

    public string Url { get; set; } = "";

    public string Reviewer { get; set; } = "";

    /// <summary>For example JAWS or NVDA, with the version.</summary>
    public string ScreenReader { get; set; } = "";

    public string Browser { get; set; } = "";

    public string Date { get; set; } = "";

    public List<ManualCheck> Checks { get; set; } = new();

    public List<ManualFinding> Findings { get; set; } = new();
}

/// <summary>The part of an accessibility review that no tool can replace: a person using the product with assistive technology.</summary>
public sealed class ManualReview
{
    public const string NotTested = "notTested";
    public const string Pass = "pass";
    public const string Fail = "fail";
    public const string NotApplicable = "notApplicable";

    private static readonly string[] Statuses = { NotTested, Pass, Fail, NotApplicable };
    private static readonly string[] Impacts = { "minor", "moderate", "serious", "critical" };

    public string Name { get; set; } = "";

    public List<ManualFlow> Flows { get; set; } = new();

    /// <summary>The questions a reviewer answers for every flow.</summary>
    public static IReadOnlyList<ManualCheck> DefaultChecks() => new List<ManualCheck>
    {
        new() { Id = "keyboard", Wcag = "2.1.1", Question = "Can every action be done with the keyboard alone, without a trap?" },
        new() { Id = "focus-visible", Wcag = "2.4.7", Question = "Is the keyboard focus always visible?" },
        new() { Id = "focus-order", Wcag = "2.4.3", Question = "Does focus move in a logical order, and does it return to a sensible place after a dialog or an action?" },
        new() { Id = "headings-landmarks", Wcag = "1.3.1", Question = "With the screen reader, can you move by headings and landmarks and understand the page structure?" },
        new() { Id = "page-title-language", Wcag = "2.4.2", Question = "Does the page have a meaningful title, and is it read in the right language?" },
        new() { Id = "link-purpose", Wcag = "2.4.4", Question = "Is the purpose of every link and button clear from its name, out of context?" },
        new() { Id = "form-labels", Wcag = "3.3.2", Question = "Does every field announce its label, its type and its instructions?" },
        new() { Id = "errors", Wcag = "3.3.1", Question = "Are errors announced and tied to their field, and does the user know what to fix?" },
        new() { Id = "images", Wcag = "1.1.1", Question = "Do informative images have a useful text alternative, and are decorative ones ignored?" },
        new() { Id = "status-messages", Wcag = "4.1.3", Question = "Are messages that appear without moving focus (saved, loading, results) announced?" },
        new() { Id = "custom-controls", Wcag = "4.1.2", Question = "Do custom controls announce their name, role, value and state?" },
        new() { Id = "dialogs", Wcag = "2.4.3", Question = "Do dialogs take focus, keep it inside, and give it back when they close?" },
        new() { Id = "reflow-zoom", Wcag = "1.4.10", Question = "At 400% zoom (or a 320 px wide window), is everything still usable without two-dimensional scrolling?" },
        new() { Id = "target-size", Wcag = "2.5.8", Question = "Are the touch and click targets large enough and not too close to each other?" },
    };

    public static ManualReview CreateTemplate(ScanConfig config) => new()
    {
        Name = config.Name,
        Flows = config.Pages.Select(page => new ManualFlow
        {
            Flow = page.Name,
            Url = page.Url,
            Checks = DefaultChecks().ToList(),
        }).ToList(),
    };

    public static ManualReview Load(string path)
    {
        using var stream = File.OpenRead(path);
        var review = JsonSerializer.Deserialize<ManualReview>(stream, ScanConfig.JsonOptions)
                     ?? throw new InvalidOperationException($"The file {path} is empty.");
        review.Validate();
        return review;
    }

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, ScanConfig.JsonOptions));

    public void Validate()
    {
        foreach (var flow in Flows)
        {
            foreach (var check in flow.Checks)
            {
                if (!Statuses.Contains(check.Status, StringComparer.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"Flow '{flow.Flow}', check '{check.Id}': status '{check.Status}' is not valid. Use notTested, pass, fail or notApplicable.");
                }
            }

            foreach (var finding in flow.Findings)
            {
                if (!Impacts.Contains(finding.Impact, StringComparer.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Flow '{flow.Flow}', finding '{finding.Title}': impact '{finding.Impact}' is not valid. Use minor, moderate, serious or critical.");
                }

                if (string.IsNullOrWhiteSpace(finding.Title))
                {
                    throw new InvalidOperationException($"Flow '{flow.Flow}' has a finding without a title.");
                }
            }
        }
    }

    /// <summary>Flows that count for the estimate: the ones where at least one check was done.</summary>
    public int ReviewedFlows => Flows.Count(flow => flow.Checks.Any(check => check.Status != NotTested) || flow.Findings.Count > 0);

    public int CountChecks(string status) => Flows.Sum(flow => flow.Checks.Count(check => check.Status == status));

    public IEnumerable<EstimateInput> ToEstimateInputs() =>
        Flows.SelectMany(flow => flow.Findings.Select(finding =>
            new EstimateInput(
                $"manual:{flow.Flow}:{finding.Title}",
                finding.Title,
                ScanAggregator.ParseImpact(finding.Impact),
                1)));
}
