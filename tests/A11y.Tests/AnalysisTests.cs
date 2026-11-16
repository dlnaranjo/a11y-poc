using A11y.Core.Analysis;
using A11y.Core.Models;

namespace A11y.Tests;

public class WcagTests
{
    [Fact]
    public void Criteria_ReadsTheCriterionFromAxeTags()
    {
        Assert.Equal(new[] { "1.4.3" }, Wcag.Criteria(new[] { "cat.color", "wcag2aa", "wcag143", "wcag21aa" }));
    }

    [Fact]
    public void Criteria_HandlesTwoDigitCriteriaAndSortsNumerically()
    {
        // 1.4.10 must come before 2.1.1, and 2.4.11 after 2.1.1, not in text order.
        Assert.Equal(new[] { "1.4.10", "2.1.1", "2.4.11" }, Wcag.Criteria(new[] { "wcag2411", "wcag211", "wcag1410" }));
    }

    [Theory]
    [InlineData("wcag2a", "A")]
    [InlineData("wcag2aa", "AA")]
    [InlineData("wcag21aa", "AA")]
    [InlineData("wcag2aaa", "AAA")]
    public void Level_ReadsTheConformanceLevel(string tag, string expected) =>
        Assert.Equal(expected, Wcag.Level(new[] { tag }));

    [Fact]
    public void Level_IsTheLowestWhenSeveralAreListed() =>
        Assert.Equal("A", Wcag.Level(new[] { "wcag2aa", "wcag21a" }));

    [Fact]
    public void Level_IsNullForRulesOutsideWcag() =>
        Assert.Null(Wcag.Level(new[] { "best-practice", "cat.aria" }));

    [Fact]
    public void BestPracticeOnly_IsTrueOnlyWithoutAnyWcagTag()
    {
        Assert.True(Wcag.IsBestPracticeOnly(new[] { "best-practice", "cat.aria" }));
        Assert.False(Wcag.IsBestPracticeOnly(new[] { "best-practice", "wcag2a" }));
        Assert.False(Wcag.IsBestPracticeOnly(new[] { "cat.aria" }));
    }
}

public class ScanAggregatorTests
{
    [Fact]
    public void SameRuleOnTwoPages_BecomesOneFindingWithAllInstances()
    {
        var scan = TestData.SampleScan();

        var imageAlt = Assert.Single(scan.Findings, finding => finding.RuleId == "image-alt");
        Assert.Equal(3, imageAlt.InstanceCount);
        Assert.Equal(2, imageAlt.PageCount);
        Assert.Equal(new[] { "1.1.1" }, imageAlt.WcagCriteria);
        Assert.Equal("A", imageAlt.WcagLevel);
    }

    [Fact]
    public void Findings_AreSortedByImpactThenByNumberOfPlaces()
    {
        var scan = TestData.SampleScan();

        Assert.Equal(new[] { "image-alt", "color-contrast", "region" }, scan.Findings.Select(finding => finding.RuleId));
    }

    [Fact]
    public void BestPracticeRule_IsMarkedAndKeepsNoCriterion()
    {
        var region = TestData.SampleScan().Findings.Single(finding => finding.RuleId == "region");

        Assert.True(region.BestPracticeOnly);
        Assert.Empty(region.WcagCriteria);
        Assert.Null(region.WcagLevel);
    }

    [Fact]
    public void IncompleteRules_BecomeItemsForAPersonToReview()
    {
        var review = Assert.Single(TestData.SampleScan().NeedsReview);

        Assert.Equal("color-contrast-enhanced", review.RuleId);
        Assert.Equal(1, review.InstanceCount);
        Assert.Equal(new[] { "Home" }, review.Pages);
    }

    [Fact]
    public void PageThatFailed_IsReportedWithItsErrorAndDoesNotCountAsScanned()
    {
        var scan = ScanAggregator.Build("x", DateTimeOffset.UtcNow, new[] { "wcag2a" }, new[]
        {
            TestData.Page("Good", "https://example.test/", new[] { TestData.Rule("image-alt", "critical", 1, "wcag2a") }),
            TestData.Page("Broken", "https://example.test/down", Array.Empty<RawRule>(), error: "Navigation failed: net::ERR_NAME_NOT_RESOLVED"),
        });

        var broken = scan.Pages.Single(page => page.Name == "Broken");
        Assert.False(broken.Succeeded);
        Assert.Contains("ERR_NAME_NOT_RESOLVED", broken.Error);
        Assert.Single(scan.Findings);
    }

    [Theory]
    [InlineData("critical", Impact.Critical)]
    [InlineData("SERIOUS", Impact.Serious)]
    [InlineData("moderate", Impact.Moderate)]
    [InlineData("minor", Impact.Minor)]
    [InlineData(null, Impact.Minor)]
    public void ParseImpact_UnderstandsAxeLevels(string? text, Impact expected) =>
        Assert.Equal(expected, ScanAggregator.ParseImpact(text));
}
