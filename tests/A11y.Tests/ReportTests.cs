using System.Globalization;
using A11y.Core.Analysis;
using A11y.Core.Estimation;
using A11y.Core.Manual;
using A11y.Core.Models;
using A11y.Core.Reporting;

namespace A11y.Tests;

public class ReportBuilderTests
{
    private static string Build(ScanResult? scan = null, ManualReview? manual = null)
    {
        scan ??= TestData.SampleScan();
        var config = new ScanConfig();
        var inputs = Estimator.FromFindings(scan.Findings).Concat(manual?.ToEstimateInputs() ?? Enumerable.Empty<EstimateInput>());
        var estimate = Estimator.Calculate(inputs, manual?.ReviewedFlows ?? 0, config.RateCard);
        return ReportBuilder.Build(scan, estimate, manual, config);
    }

    [Fact]
    public void Report_HasTheStructureAScreenReaderUserNeeds()
    {
        var html = Build();

        Assert.Contains("<html lang=\"en\">", html);
        Assert.Contains("<title>Accessibility scan report: Sample site</title>", html);
        Assert.Equal(1, CountOf(html, "<h1>"));
        Assert.Contains("<a class=\"skip\" href=\"#main\">", html);
        Assert.Contains("<main id=\"main\">", html);
        Assert.Contains("<caption>", html);
        Assert.Contains("<th scope=\"col\">", html);
        Assert.Contains("<th scope=\"row\">", html);
    }

    [Fact]
    public void Report_ListsTheFindingsAndLinksToTheirDetail()
    {
        var html = Build();

        Assert.Contains("href=\"#rule-image-alt\"", html);
        Assert.Contains("id=\"rule-image-alt\"", html);
        Assert.Contains("Help for image-alt", html);
        Assert.Contains("1.1.1 (level A)", html);
        Assert.Contains("Best practice, not a WCAG criterion", html);
        Assert.Contains("https://example.test/rules/image-alt", html);
    }

    [Fact]
    public void Report_StatesTheLimitsOfAutomaticTesting_AndThatTheEstimateIsAnAssumption()
    {
        var html = Build();

        Assert.Contains("Automatic checks find only part of the accessibility problems", html);
        Assert.Contains("not measurements", html);
        Assert.Contains("No manual review was included", html);
    }

    [Fact]
    public void Report_EscapesWhateverTheScannedSiteContains()
    {
        var hostile = TestData.Page("Evil <b>", "https://example.test/?q=<script>", new[]
        {
            new RawRule("image-alt", "critical", "Help <script>alert(1)</script>", "Desc", "https://example.test/x",
                new[] { "wcag2a", "wcag111" },
                new[] { new RawNode("<script>alert(1)</script>", "<img onerror=\"alert(2)\">", "x") }),
        });

        var html = Build(ScanAggregator.Build("Hostile <i>", DateTimeOffset.UtcNow, new[] { "wcag2a" }, new[] { hostile }));

        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("<img onerror", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
    }

    [Fact]
    public void Report_WritesNumbersWithADotWhateverTheMachineLanguage()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("es-ES");
        try
        {
            var html = Build();

            Assert.Matches(@"\d+\.\d hours, \d+\.\d\d USD", html);
            Assert.DoesNotMatch(@"\d+,\d hours", html);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Report_WithManualReview_ShowsChecksFindingsAndWhoDidIt()
    {
        var manual = new ManualReview
        {
            Name = "Sample site",
            Flows =
            {
                new ManualFlow
                {
                    Flow = "Checkout", Reviewer = "David", ScreenReader = "JAWS 2026", Browser = "Edge", Date = "2026-11-16",
                    Checks =
                    {
                        new ManualCheck { Id = "keyboard", Wcag = "2.1.1", Question = "Keyboard only?", Status = ManualReview.Fail, Notes = "Trapped in the date picker" },
                        new ManualCheck { Id = "images", Wcag = "1.1.1", Question = "Alt text?", Status = ManualReview.Pass },
                    },
                    Findings = { new ManualFinding { Title = "Date picker traps focus", Wcag = "2.1.2", Impact = "serious", Steps = "Tab into the picker", Evidence = "Recording 12" } },
                },
            },
        };

        var html = Build(manual: manual);

        Assert.Contains("Checkout", html);
        Assert.Contains("JAWS 2026", html);
        Assert.Contains("Failed", html);
        Assert.Contains("Date picker traps focus", html);
        Assert.Contains("1 of 1 flows reviewed", html);
        Assert.DoesNotContain("No manual review was included", html);
    }

    [Fact]
    public void ManualFindings_CountInTheEstimate()
    {
        var scan = ScanAggregator.Build("x", DateTimeOffset.UtcNow, new[] { "wcag2a" }, new[] { TestData.Page("P", "https://example.test/", Array.Empty<RawRule>()) });
        var manual = new ManualReview
        {
            Flows = { new ManualFlow { Flow = "F", Findings = { new ManualFinding { Title = "Trap", Impact = "critical" } } } },
        };

        var estimate = Estimator.Calculate(Estimator.FromFindings(scan.Findings).Concat(manual.ToEstimateInputs()), manual.ReviewedFlows, new RateCard());

        // critical, 1 place = 2.0 + 0.25 = 2.25 -> 2.3 (the flow counts as reviewed: 2 h of manual work)
        Assert.Equal(2.3, estimate.FixHours, 5);
        Assert.Equal(2.0, estimate.ManualReviewHours, 5);
    }

    private static int CountOf(string text, string part) => (text.Length - text.Replace(part, "").Length) / part.Length;
}

public class CsvExporterTests
{
    [Fact]
    public void Csv_HasTheHeaderAndOneBugPerFinding()
    {
        var scan = TestData.SampleScan();

        var lines = CsvExporter.Build(scan).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(CsvExporter.Header, lines[0].TrimEnd('\r'));
        Assert.Equal(scan.Findings.Count, lines.Count(line => line.StartsWith("Bug,", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(Impact.Critical, "1 - Critical", 1)]
    [InlineData(Impact.Serious, "2 - High", 2)]
    [InlineData(Impact.Moderate, "3 - Medium", 3)]
    [InlineData(Impact.Minor, "4 - Low", 4)]
    public void Map_TranslatesImpactToAzureDevOpsSeverityAndPriority(Impact impact, string severity, int priority) =>
        Assert.Equal((severity, priority), CsvExporter.Map(impact));

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("two\nlines", "\"two\nlines\"")]
    public void Field_QuotesWhenNeeded(string value, string expected) =>
        Assert.Equal(expected, CsvExporter.Field(value));

    [Fact]
    public void ReproSteps_EncodeTheContentOfTheScannedSite()
    {
        var hostile = TestData.Page("P", "https://example.test/", new[]
        {
            new RawRule("image-alt", "critical", "Help", "Desc <script>x</script>", "https://example.test/x",
                new[] { "wcag2a" }, new[] { new RawNode("img[src=\"a,b\"]", "<img>", "x") }),
        });

        var csv = CsvExporter.Build(ScanAggregator.Build("x", DateTimeOffset.UtcNow, new[] { "wcag2a" }, new[] { hostile }));

        Assert.DoesNotContain("<script>", csv);
        Assert.Contains("&lt;script&gt;", csv);
    }

    [Fact]
    public void Tags_IncludeTheRuleAndTheWcagCriteria()
    {
        var csv = CsvExporter.Build(TestData.SampleScan());

        Assert.Contains("accessibility; image-alt; wcag-1.1.1", csv);
    }
}

public class ManualReviewTests
{
    [Fact]
    public void Template_HasOneFlowPerPageWithEveryDefaultCheckNotTested()
    {
        var config = new ScanConfig
        {
            Name = "Shop",
            Pages = { new PageSpec { Name = "Home", Url = "https://example.test/" }, new PageSpec { Name = "Cart", Url = "https://example.test/cart" } },
        };

        var template = ManualReview.CreateTemplate(config);

        Assert.Equal(2, template.Flows.Count);
        Assert.All(template.Flows, flow =>
        {
            Assert.Equal(ManualReview.DefaultChecks().Count, flow.Checks.Count);
            Assert.All(flow.Checks, check => Assert.Equal(ManualReview.NotTested, check.Status));
        });
        Assert.Equal(0, template.ReviewedFlows);
    }

    [Fact]
    public void SaveThenLoad_KeepsEverything()
    {
        var path = Path.Combine(Path.GetTempPath(), $"a11y-manual-{Guid.NewGuid():N}.json");
        try
        {
            var review = ManualReview.CreateTemplate(new ScanConfig { Name = "Shop", Pages = { new PageSpec { Name = "Home", Url = "https://example.test/" } } });
            review.Flows[0].Checks[0].Status = ManualReview.Fail;
            review.Flows[0].Findings.Add(new ManualFinding { Title = "Trap", Impact = "serious", Wcag = "2.1.2" });
            review.Save(path);

            var loaded = ManualReview.Load(path);

            Assert.Equal(ManualReview.Fail, loaded.Flows[0].Checks[0].Status);
            Assert.Equal("Trap", loaded.Flows[0].Findings[0].Title);
            Assert.Equal(1, loaded.ReviewedFlows);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Validate_RejectsAnUnknownStatus()
    {
        var review = new ManualReview { Flows = { new ManualFlow { Flow = "F", Checks = { new ManualCheck { Id = "keyboard", Status = "ok" } } } } };

        var error = Assert.Throws<InvalidOperationException>(review.Validate);
        Assert.Contains("keyboard", error.Message);
        Assert.Contains("notTested, pass, fail or notApplicable", error.Message);
    }

    [Fact]
    public void Validate_RejectsAnUnknownImpactAndAFindingWithoutTitle()
    {
        var badImpact = new ManualReview { Flows = { new ManualFlow { Flow = "F", Findings = { new ManualFinding { Title = "T", Impact = "huge" } } } } };
        var noTitle = new ManualReview { Flows = { new ManualFlow { Flow = "F", Findings = { new ManualFinding { Title = " ", Impact = "minor" } } } } };

        Assert.Contains("impact 'huge'", Assert.Throws<InvalidOperationException>(badImpact.Validate).Message);
        Assert.Contains("without a title", Assert.Throws<InvalidOperationException>(noTitle.Validate).Message);
    }

    [Fact]
    public void CountChecks_AddsUpAcrossFlows()
    {
        var review = new ManualReview
        {
            Flows =
            {
                new ManualFlow { Flow = "A", Checks = { new ManualCheck { Status = ManualReview.Pass }, new ManualCheck { Status = ManualReview.Fail } } },
                new ManualFlow { Flow = "B", Checks = { new ManualCheck { Status = ManualReview.Pass } } },
            },
        };

        Assert.Equal(2, review.CountChecks(ManualReview.Pass));
        Assert.Equal(1, review.CountChecks(ManualReview.Fail));
        Assert.Equal(2, review.ReviewedFlows);
    }
}
