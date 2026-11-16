using A11y.Core.Analysis;
using A11y.Core.Estimation;
using A11y.Core.Models;
using A11y.Core.Reporting;
using A11y.Scanner;

namespace A11y.Tests;

/// <summary>Runs a test only when an Edge or Chrome is installed; on other machines it is skipped, not failed.</summary>
public sealed class BrowserFactAttribute : FactAttribute
{
    public BrowserFactAttribute()
    {
        if (!BrowserScanner.IsBrowserAvailable(new BrowserSpec { Channel = "" }))
        {
            Skip = "No Edge or Chrome was found on this machine.";
        }
    }
}

/// <summary>End to end tests with a real browser and the real engine, against pages in the samples folder.</summary>
public class BrowserTests
{
    private static string SampleUrl(string file) =>
        new Uri(Path.Combine(AppContext.BaseDirectory, "samples", file)).AbsoluteUri;

    private static ScanConfig Config(params PageSpec[] pages)
    {
        var config = new ScanConfig();
        config.Browser.Channel = "";
        config.Browser.SettleMs = 200;
        config.Browser.TimeoutMs = 20000;
        config.DelayMs = 0;
        config.Pages.AddRange(pages);
        return config;
    }

    [BrowserFact]
    public async Task BadPage_IsScannedAndTheExpectedRulesFail()
    {
        var config = Config(new PageSpec { Name = "Bad", Url = SampleUrl("bad-page.html") });

        var pages = await BrowserScanner.ScanAsync(config);
        var scan = ScanAggregator.Build("bad", DateTimeOffset.UtcNow, config.Tags, pages);

        Assert.True(scan.Pages[0].Succeeded, scan.Pages[0].Error);
        var rules = scan.Findings.Select(finding => finding.RuleId).ToHashSet();
        foreach (var expected in new[] { "image-alt", "label", "button-name", "link-name", "color-contrast", "document-title", "html-has-lang" })
        {
            Assert.Contains(expected, rules);
        }

        Assert.Equal("4.10.2", scan.EngineVersion);
        Assert.Contains(scan.Findings, finding => finding.RuleId == "image-alt" && finding.WcagCriteria.Contains("1.1.1") && finding.Impact == Impact.Critical);
    }

    [BrowserFact]
    public async Task Steps_AreRunBeforeTheScan_SoProblemsThatAppearLaterAreFound()
    {
        var page = new PageSpec
        {
            Name = "Flow",
            Url = SampleUrl("flow-page.html"),
            Steps =
            {
                new StepSpec { Action = "fill", Selector = "#query", Value = "shoes" },
                new StepSpec { Action = "click", Selector = "#go" },
                new StepSpec { Action = "waitFor", Selector = "#added" },
            },
        };
        var config = Config(page);

        var withoutSteps = await BrowserScanner.ScanAsync(Config(new PageSpec { Name = "Flow", Url = page.Url }));
        var withSteps = await BrowserScanner.ScanAsync(config);

        Assert.DoesNotContain(withoutSteps[0].Violations, rule => rule.RuleId == "image-alt");
        Assert.Contains(withSteps[0].Violations, rule => rule.RuleId == "image-alt");
    }

    [BrowserFact]
    public async Task APageThatCannotBeOpened_IsReportedAsAnErrorAndDoesNotStopTheOthers()
    {
        var config = Config(
            new PageSpec { Name = "Missing", Url = new Uri(Path.Combine(AppContext.BaseDirectory, "samples", "does-not-exist.html")).AbsoluteUri },
            new PageSpec { Name = "Good", Url = SampleUrl("flow-page.html") });

        var pages = await BrowserScanner.ScanAsync(config);

        Assert.NotNull(pages[0].Error);
        Assert.Null(pages[1].Error);
    }

    [BrowserFact]
    public async Task AStepWithAMissingElement_FailsThatPageWithAClearMessage()
    {
        var config = Config(new PageSpec
        {
            Name = "Flow",
            Url = SampleUrl("flow-page.html"),
            Steps = { new StepSpec { Action = "click", Selector = "#nope" } },
        });
        config.Browser.TimeoutMs = 1500;

        var pages = await BrowserScanner.ScanAsync(config);

        Assert.Contains("#nope", pages[0].Error);
    }

    [BrowserFact]
    public async Task AMissingEnvironmentVariableInAStep_FailsThePageWithoutEchoingAnything()
    {
        var config = Config(new PageSpec
        {
            Name = "Flow",
            Url = SampleUrl("flow-page.html"),
            Steps = { new StepSpec { Action = "fill", Selector = "#query", Value = "${A11Y_TEST_SURELY_NOT_SET}" } },
        });

        var pages = await BrowserScanner.ScanAsync(config);

        Assert.Contains("A11Y_TEST_SURELY_NOT_SET", pages[0].Error);
    }

    /// <summary>
    /// The report must meet the standard it measures. The generated report is scanned with the same engine,
    /// with WCAG 2.2 AA and the best practice rules, and must come back clean.
    /// </summary>
    [BrowserFact]
    public async Task TheGeneratedReport_PassesItsOwnScan()
    {
        var config = Config(new PageSpec { Name = "Bad", Url = SampleUrl("bad-page.html") });
        var pages = await BrowserScanner.ScanAsync(config);
        var scan = ScanAggregator.Build("Bad demo page", DateTimeOffset.UtcNow, config.Tags, pages);
        var estimate = Estimator.Calculate(Estimator.FromFindings(scan.Findings), 1, config.RateCard);
        var html = ReportBuilder.Build(scan, estimate, null, config);

        var path = Path.Combine(Path.GetTempPath(), $"a11y-report-{Guid.NewGuid():N}.html");
        File.WriteAllText(path, html);
        try
        {
            var reportConfig = Config(new PageSpec { Name = "Report", Url = new Uri(path).AbsoluteUri });
            reportConfig.Tags.Add("best-practice");

            var reportPages = await BrowserScanner.ScanAsync(reportConfig);
            var reportScan = ScanAggregator.Build("report", DateTimeOffset.UtcNow, reportConfig.Tags, reportPages);

            Assert.True(reportScan.Pages[0].Succeeded, reportScan.Pages[0].Error);
            var problems = string.Join("; ", reportScan.Findings.Select(f => $"{f.RuleId} ({f.Impact}): {string.Join(" | ", f.Instances.Take(3).Select(i => i.Selector))}"));
            Assert.True(reportScan.Findings.Count == 0, $"The report has accessibility problems: {problems}");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
