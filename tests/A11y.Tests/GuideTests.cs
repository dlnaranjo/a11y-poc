using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using A11y.Api;
using A11y.Core.Analysis;
using A11y.Core.Guide;
using A11y.Core.Models;
using A11y.Core.Reporting;

namespace A11y.Tests;

public class WcagTargetTests
{
    [Fact]
    public void TheDefault_IsTwoPointTwoAA_AndRunsTheRulesThatEveryScanHasAlwaysRun()
    {
        Assert.Equal(new WcagTarget("2.2", "AA"), WcagTarget.Default);
        Assert.Equal(new[] { "wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa" }, WcagTarget.Default.Tags);
        Assert.Equal(WcagTarget.Default.Tags.OrderBy(tag => tag), new ScanConfig().Tags.OrderBy(tag => tag));
    }

    [Theory]
    [InlineData("2.0", "A", "wcag2a")]
    [InlineData("2.0", "AA", "wcag2a,wcag2aa")]
    [InlineData("2.0", "AAA", "wcag2a,wcag2aa,wcag2aaa")]
    [InlineData("2.1", "A", "wcag2a,wcag21a")]
    [InlineData("2.1", "AA", "wcag2a,wcag2aa,wcag21a,wcag21aa")]
    [InlineData("2.2", "A", "wcag2a,wcag21a")]
    [InlineData("2.2", "AA", "wcag2a,wcag2aa,wcag21a,wcag21aa,wcag22aa")]
    [InlineData("2.2", "AAA", "wcag2a,wcag2aa,wcag2aaa,wcag21a,wcag21aa,wcag22aa")]
    public void ALevelIncludesTheLowerOnes_AndAVersionIncludesTheEarlierOnes(string version, string level, string expected) =>
        Assert.Equal(expected.Split(','), new WcagTarget(version, level).Tags);

    [Theory]
    [InlineData("2.2", "AA", null)]
    [InlineData("2.0", "a", null)]
    [InlineData(" 2.1 ", " aaa ", null)]
    [InlineData("3.0", "AA", "version")]
    [InlineData("2.2", "AAAA", "level")]
    [InlineData("2", "AA", "version")]
    [InlineData(null, "AA", "version")]
    [InlineData("2.2", null, "level")]
    public void OnlyKnownVersionsAndLevelsAreAccepted_WhateverTheirCase(string? version, string? level, string? problem)
    {
        var result = WcagTarget.Check(version, level);

        if (problem is null)
        {
            Assert.Null(result);
        }
        else
        {
            Assert.Contains(problem, result);
        }
    }

    [Fact]
    public void Create_NormalisesTheText() => Assert.Equal(new WcagTarget("2.1", "AA"), WcagTarget.Create(" 2.1 ", " aa "));

    [Fact]
    public void FromTags_RecognisesATarget_AndIgnoresTagsThatAreNotAboutLevels()
    {
        Assert.Equal(new WcagTarget("2.2", "AA"), WcagTarget.FromTags(WcagTarget.Default.Tags.Append("best-practice").Append("cat.aria")));
        Assert.Equal(new WcagTarget("2.0", "AA"), WcagTarget.FromTags(new[] { "wcag2a", "wcag2aa" }));
        Assert.Equal(new WcagTarget("2.2", "AAA"), WcagTarget.FromTags(new WcagTarget("2.2", "AAA").Tags));
    }

    [Fact]
    public void FromTags_SaysNothingAboutACustomSelection()
    {
        Assert.Null(WcagTarget.FromTags(new[] { "wcag2aa" }));
        Assert.Null(WcagTarget.FromTags(new[] { "best-practice" }));
        Assert.Null(WcagTarget.FromTags(new[] { "wcag2a", "wcag22aa" }));
    }

    [Fact]
    public void TheNameOfATarget_IsReadable() => Assert.Equal("WCAG 2.2 level AA", WcagTarget.Default.ToString());

    [Fact]
    public void TheTargetOfAScan_IsWhatWasAskedFor_NotWhatTheTagsLookLike()
    {
        // Two point two A has the same rules as two point one A: the axe engine has no extra rule for it. The scan still says what was asked.
        var asked = new WcagTarget("2.2", "A");

        var scan = ScanAggregator.Build("x", DateTimeOffset.UtcNow, asked.Tags, Array.Empty<PageScan>(), asked);
        var guessed = ScanAggregator.Build("x", DateTimeOffset.UtcNow, asked.Tags, Array.Empty<PageScan>());

        Assert.Equal(asked, scan.Target);
        Assert.Equal(new WcagTarget("2.1", "A"), guessed.Target);
    }
}

public class TargetRequestTests
{
    private static ScanRequest Request(ScanRequest.TargetRequest? target, List<string>? tags = null) => new()
    {
        Pages = new List<PageSpec> { new() { Name = "Home", Url = "https://93.184.216.34/" } },
        Target = target,
        Tags = tags,
    };

    [Fact]
    public void WithoutATarget_NothingChanges()
    {
        var config = Request(null).ToConfig(new ApiOptions());

        Assert.Null(config.Target);
        Assert.Equal(new ScanConfig().Tags, config.Tags);
        Assert.Equal(new List<string> { "wcag2a", "best-practice" }, Request(null, new List<string> { "wcag2a", "best-practice" }).ToConfig(new ApiOptions()).Tags);
    }

    [Fact]
    public void ATarget_ChoosesTheRules_AndTagsAreAddedOnTop()
    {
        var request = Request(new ScanRequest.TargetRequest { Version = "2.1", Level = "aa" }, new List<string> { "best-practice", "wcag2a" });

        var config = request.ToConfig(new ApiOptions());

        Assert.Null(request.Validate(new ApiOptions()));
        Assert.Equal(new WcagTarget("2.1", "AA"), config.Target);
        Assert.Equal(new[] { "wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "best-practice" }, config.Tags);
    }

    [Theory]
    [InlineData("3.0", "AA")]
    [InlineData("2.2", "B")]
    [InlineData(null, "AA")]
    [InlineData("2.2", null)]
    public void AnUnknownTarget_IsRefused(string? version, string? level) =>
        Assert.StartsWith("target:", Request(new ScanRequest.TargetRequest { Version = version, Level = level }).Validate(new ApiOptions()));

    [Fact]
    public async Task ThroughTheApi_TheTargetReachesTheRunnerAndTheResult_AndABadOneIsRefused()
    {
        var runner = new FakeRunner();
        await using var api = await ApiFixture.StartAsync(runner);

        var bad = await api.Client.PostAsync("/api/scans", ApiFixture.Json(new
        {
            pages = new[] { new { name = "Home", url = "https://93.184.216.34/" } },
            target = new { version = "9.9", level = "AA" },
        }));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Empty(runner.Calls);

        var id = (await api.PostScanAsync(new
        {
            pages = new[] { new { name = "Home", url = "https://93.184.216.34/" } },
            target = new { version = "2.1", level = "A" },
            tags = new[] { "best-practice" },
        })).GetProperty("id").GetString()!;
        await api.WaitForAsync(id, "completed");

        var config = Assert.Single(runner.Calls);
        Assert.Equal(new[] { "wcag2a", "wcag21a", "best-practice" }, config.Tags);
        var scan = await api.Client.GetFromJsonAsync<JsonElement>($"/api/scans/{id}/scan.json");
        Assert.Equal("2.1", scan.GetProperty("target").GetProperty("version").GetString());
        Assert.Equal("A", scan.GetProperty("target").GetProperty("level").GetString());
        Assert.False(scan.GetProperty("target").TryGetProperty("tags", out _));
    }
}

public class WcagGuideTests
{
    [Fact]
    public void TheGuide_HasEveryCriterionOfLevelsAAndAA_OfWcagTwoPointTwoAndTheOneThatWasRemoved()
    {
        var all = WcagGuide.All;

        Assert.Equal(56, all.Count);
        Assert.Equal(32, all.Count(criterion => criterion.Level == "A"));
        Assert.Equal(24, all.Count(criterion => criterion.Level == "AA"));
        Assert.Equal(all.Count, all.Select(criterion => criterion.Id).Distinct().Count());
        Assert.Equal(new[] { "4.1.1" }, all.Where(criterion => criterion.RemovedIn is not null).Select(criterion => criterion.Id));
    }

    [Fact]
    public void EveryCriterion_HasWhatATesterNeeds()
    {
        foreach (var criterion in WcagGuide.All)
        {
            var who = $"{criterion.Id} {criterion.Name}";
            Assert.Matches(@"^[1-4]\.\d{1,2}\.\d{1,2}$", criterion.Id);
            Assert.False(string.IsNullOrWhiteSpace(criterion.Name), who);
            Assert.Contains(criterion.Level, new[] { "A", "AA" });
            Assert.Contains(criterion.Since, WcagTarget.Versions);
            Assert.Contains(criterion.Coverage, Coverage.All);
            Assert.Contains(criterion.Scope, new[] { "page", "flow", "site" });
            Assert.False(string.IsNullOrWhiteSpace(criterion.Intent), who);
            Assert.True(criterion.HowToTest.Count >= 2, $"{who} needs at least two steps");
            Assert.All(criterion.HowToTest, step => Assert.False(string.IsNullOrWhiteSpace(step), who));
            Assert.NotEmpty(criterion.Tools);
            Assert.False(string.IsNullOrWhiteSpace(criterion.PassWhen), who);
            Assert.False(string.IsNullOrWhiteSpace(criterion.FailWhen), who);
            Assert.NotEmpty(criterion.Principle);
            Assert.Matches(@"^\d\.\d [A-Z]", criterion.Guideline);
        }
    }

    [Fact]
    public void TheCriteria_AreInTheOrderOfTheStandard()
    {
        var ids = WcagGuide.All.Select(criterion => criterion.Id).ToList();

        Assert.True(ids.IndexOf("1.4.5") < ids.IndexOf("1.4.10"), "1.4.10 comes after 1.4.5");
        Assert.True(ids.IndexOf("2.4.7") < ids.IndexOf("2.4.11"));
        Assert.Equal("1.1.1", ids[0]);
        Assert.Equal("4.1.3", ids[^1]);
    }

    // The numbers of the standard itself: 2.0 has 25 A and 13 AA, 2.1 has 30 and 20, 2.2 has 31 and 24 (4.1.1 left in 2.2).
    [Theory]
    [InlineData("2.0", "A", 25)]
    [InlineData("2.0", "AA", 38)]
    [InlineData("2.1", "A", 30)]
    [InlineData("2.1", "AA", 50)]
    [InlineData("2.2", "A", 31)]
    [InlineData("2.2", "AA", 55)]
    [InlineData("2.2", "AAA", 55)]
    public void ForATarget_TheGuideHasExactlyTheCriteriaOfTheStandard(string version, string level, int expected) =>
        Assert.Equal(expected, WcagGuide.For(new WcagTarget(version, level)).Count);

    [Fact]
    public void TheSummaryOfTwoPointTwoAA_SaysHowMuchTheEngineCanTouch()
    {
        var summary = WcagGuide.Summarize(new WcagTarget("2.2", "AA"));

        Assert.Equal(55, summary.OfficialCriteria);
        Assert.Equal(55, summary.InGuide);
        Assert.Equal(0, summary.NotInGuide);
        Assert.Equal(7, summary.ByCoverage[Coverage.Engine]);
        Assert.Equal(16, summary.ByCoverage[Coverage.Partial]);
        Assert.Equal(15, summary.ByCoverage[Coverage.Exploration]);
        Assert.Equal(11, summary.ByCoverage[Coverage.Judgment]);
        Assert.Equal(6, summary.ByCoverage[Coverage.Multipage]);
        Assert.Equal(23, summary.WithAutomaticRule);
        Assert.Equal(32, summary.ByHandOnly);
    }

    [Fact]
    public void ForTripleA_TheGuideSaysHowManyCriteriaItDoesNotHaveYet()
    {
        var summary = WcagGuide.Summarize(new WcagTarget("2.2", "AAA"));

        Assert.Equal(86, summary.OfficialCriteria);
        Assert.Equal(55, summary.InGuide);
        Assert.Equal(31, summary.NotInGuide);
    }

    [Fact]
    public void TheRemovedCriterion_IsOnlyInTheVersionsThatHadIt()
    {
        Assert.Contains(WcagGuide.For(new WcagTarget("2.1", "AA")), criterion => criterion.Id == "4.1.1");
        Assert.DoesNotContain(WcagGuide.For(new WcagTarget("2.2", "AA")), criterion => criterion.Id == "4.1.1");
    }

    [Fact]
    public void TheCriteriaThatWcagTwoPointTwoAdded_AreNotInEarlierVersions()
    {
        var two1 = WcagGuide.For(new WcagTarget("2.1", "AA")).Select(criterion => criterion.Id).ToHashSet();
        var two0 = WcagGuide.For(new WcagTarget("2.0", "AA")).Select(criterion => criterion.Id).ToHashSet();

        foreach (var added in new[] { "2.4.11", "2.5.7", "2.5.8", "3.2.6", "3.3.7", "3.3.8" })
        {
            Assert.DoesNotContain(added, two1);
        }

        foreach (var added in new[] { "1.3.4", "1.3.5", "1.4.10", "1.4.11", "1.4.12", "1.4.13", "2.1.4", "2.5.1", "2.5.2", "2.5.3", "2.5.4", "4.1.3" })
        {
            Assert.DoesNotContain(added, two0);
            Assert.Contains(added, two1);
        }
    }

    [Fact]
    public void TheLabelsOfTheCoverage_AreTheSameWordsEverywhere()
    {
        foreach (var coverage in Coverage.All)
        {
            Assert.NotEqual(coverage, Coverage.Label(coverage));
        }

        Assert.True(Coverage.HasAutomaticRule(Coverage.Engine));
        Assert.True(Coverage.HasAutomaticRule(Coverage.Partial));
        Assert.False(Coverage.HasAutomaticRule(Coverage.Judgment));
    }

    /// <summary>
    /// The guide says which criteria the engine has a rule for. This test asks the engine itself, so that when axe-core is updated and
    /// gains or loses a rule, the guide cannot silently go on telling something that is no longer true.
    /// </summary>
    [BrowserFact]
    public async Task WhatTheGuideSaysAboutTheEngine_IsWhatTheEngineReallyHas()
    {
        await using var ui = await UiBrowser.StartAsync();
        await ui.GoToAsync("about:blank");

        var rules = await ui.AxeRulesAsync();

        var criteriaWithRules = rules
            .SelectMany(rule => rule.Tags)
            .Select(tag => Regex.Match(tag, @"^wcag(\d)(\d)(\d+)$"))
            .Where(match => match.Success)
            .Select(match => $"{match.Groups[1].Value}.{match.Groups[2].Value}.{match.Groups[3].Value}")
            .ToHashSet();

        foreach (var criterion in WcagGuide.All)
        {
            Assert.True(
                criterion.HasAutomaticRule == criteriaWithRules.Contains(criterion.Id),
                $"{criterion.Id} {criterion.Name} is marked '{criterion.Coverage}' in the guide, but the engine "
                + (criteriaWithRules.Contains(criterion.Id) ? "has" : "has no") + " rule for it.");
        }

        // The criteria that have rules and are not in the guide are the AAA ones, which the guide does not cover yet.
        var notInGuide = criteriaWithRules.Except(WcagGuide.All.Select(criterion => criterion.Id)).OrderBy(id => id).ToList();
        Assert.Equal(new[] { "1.4.6", "2.1.3", "2.2.4", "2.4.9", "3.2.5" }, notInGuide);
    }
}

public class GuideInterfaceTests
{
    [Fact]
    public async Task TheGuideApi_NeedsAKey_AnswersTwoPointTwoAAByDefault_AndRefusesWhatItDoesNotKnow()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        using var anonymous = new HttpClient { BaseAddress = api.Client.BaseAddress };

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/guide")).StatusCode);

        var guide = await api.Client.GetFromJsonAsync<JsonElement>("/api/guide");
        Assert.Equal("2.2", guide.GetProperty("target").GetProperty("version").GetString());
        Assert.Equal("AA", guide.GetProperty("target").GetProperty("level").GetString());
        Assert.Equal(55, guide.GetProperty("officialCriteria").GetInt32());
        Assert.Equal(55, guide.GetProperty("criteria").GetArrayLength());
        Assert.Equal(23, guide.GetProperty("withAutomaticRule").GetInt32());
        Assert.Equal(32, guide.GetProperty("byHandOnly").GetInt32());
        var first = guide.GetProperty("criteria")[0];
        Assert.Equal("1.1.1", first.GetProperty("id").GetString());
        Assert.Equal("partial", first.GetProperty("coverage").GetString());
        Assert.True(first.GetProperty("automatic").GetBoolean());
        Assert.True(first.GetProperty("howToTest").GetArrayLength() >= 2);

        var older = await api.Client.GetFromJsonAsync<JsonElement>("/api/guide?version=2.0&level=a");
        Assert.Equal(25, older.GetProperty("criteria").GetArrayLength());

        Assert.Equal(HttpStatusCode.BadRequest, (await api.Client.GetAsync("/api/guide?version=9.9")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.Client.GetAsync("/api/guide?level=Z")).StatusCode);
    }

    [Fact]
    public void TheReport_SaysWhatItWasCheckedAgainst_AndWhatNoScanCanTellYou()
    {
        var config = new ScanConfig();
        var scan = TestData.SampleScan() with { Target = new WcagTarget("2.2", "AA") };
        var estimate = A11y.Core.Estimation.Estimator.Calculate(A11y.Core.Estimation.Estimator.FromFindings(scan.Findings), 1, config.RateCard);

        var html = ReportBuilder.Build(scan, estimate, null, config);

        Assert.Contains("Checked against WCAG 2.2 level AA.", html);
        Assert.Contains("What this scan can and cannot tell you", html);
        Assert.Contains("WCAG 2.2 level AA has 55 success criteria", html);
        Assert.Contains("23 of the 55", html);
        Assert.Contains("32 of them can only be checked by a person", html);
        Assert.Contains("2.4.7 Focus Visible", html);
        Assert.Contains("Conformance with a level cannot be claimed from this scan alone.", html);
        Assert.DoesNotContain("are not in the manual test guide yet", html);
    }

    [Fact]
    public void TheReportOfACustomSelectionOfRules_SaysItCannotMeasureCoverage()
    {
        var config = new ScanConfig();
        var scan = TestData.SampleScan() with { Target = null, Tags = new[] { "wcag2aa" } };
        var estimate = A11y.Core.Estimation.Estimator.Calculate(A11y.Core.Estimation.Estimator.FromFindings(scan.Findings), 1, config.RateCard);

        var html = ReportBuilder.Build(scan, estimate, null, config);

        Assert.Contains("chosen one by one", html);
        Assert.DoesNotContain("Checked against", html);
    }

    [Fact]
    public void ForTripleA_TheReportSaysThatTheAaaCriteriaAreNotInTheGuideYet()
    {
        var config = new ScanConfig();
        var scan = TestData.SampleScan() with { Target = new WcagTarget("2.2", "AAA") };
        var estimate = A11y.Core.Estimation.Estimator.Calculate(A11y.Core.Estimation.Estimator.FromFindings(scan.Findings), 1, config.RateCard);

        var html = ReportBuilder.Build(scan, estimate, null, config);

        Assert.Contains("31 criteria of WCAG 2.2 level AAA are not in the manual test guide yet", html);
    }
}

/// <summary>Every target really runs in the engine, and a bigger target never finds less than a smaller one.</summary>
public class WcagTargetBrowserTests
{
    private static async Task<HashSet<string>> FailedRulesAsync(WcagTarget target)
    {
        var config = new ScanConfig { Tags = target.Tags.ToList(), Target = target };
        config.Browser.Channel = "";
        config.Browser.SettleMs = 100;
        config.DelayMs = 0;
        config.Pages.Add(new PageSpec { Name = "Bad", Url = new Uri(Path.Combine(AppContext.BaseDirectory, "samples", "bad-page.html")).AbsoluteUri });

        var pages = await A11y.Scanner.BrowserScanner.ScanAsync(config);

        Assert.Null(pages[0].Error);
        return pages[0].Violations.Select(rule => rule.RuleId).ToHashSet();
    }

    [BrowserFact]
    public async Task ABiggerTarget_FindsAtLeastWhatASmallerOneFinds_AndLevelAAAddsTheAARules()
    {
        var twoOhA = await FailedRulesAsync(new WcagTarget("2.0", "A"));
        var twoOhAA = await FailedRulesAsync(new WcagTarget("2.0", "AA"));
        var twoOneAA = await FailedRulesAsync(new WcagTarget("2.1", "AA"));
        var twoTwoAA = await FailedRulesAsync(new WcagTarget("2.2", "AA"));
        var twoTwoAAA = await FailedRulesAsync(new WcagTarget("2.2", "AAA"));

        Assert.Contains("image-alt", twoOhA);                  // level A
        Assert.DoesNotContain("color-contrast", twoOhA);       // level AA: not part of A
        Assert.Contains("color-contrast", twoOhAA);
        Assert.Subset(twoOhAA, twoOhA);
        Assert.Subset(twoOneAA, twoOhAA);
        Assert.Subset(twoTwoAA, twoOneAA);
        Assert.Subset(twoTwoAAA, twoTwoAA);
    }
}

public class GuideBrowserTests
{
    private static async Task<UiBrowser> SignedInAsync(ApiFixture api)
    {
        var ui = await UiBrowser.StartAsync();
        var origin = api.Client.BaseAddress!.ToString().TrimEnd('/');
        await ui.GoToAsync(origin + "/");
        await ui.WaitUntilAsync("!document.getElementById('signin').hidden");
        await ui.FillAsync("#key", ApiFixture.Key);
        await ui.ClickAsync("#signin-form button[type=submit]");
        await ui.WaitUntilAsync("!document.getElementById('app').hidden");
        return ui;
    }

    [BrowserFact]
    public async Task TheGuidePage_ShowsTheCriteria_FiltersThem_ChangesWithTheTarget_AndPassesAxeInEveryState()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        await using var ui = await SignedInAsync(api);
        var origin = api.Client.BaseAddress!.ToString().TrimEnd('/');

        // The way in is the navigation of the first page.
        Assert.Equal("/guide", await ui.EvalAsync("document.querySelector('nav a[href=\"/guide\"]').getAttribute('href')"));

        await ui.GoToAsync(origin + "/guide");
        await ui.WaitUntilAsync("document.querySelectorAll('#criteria article').length === 55");
        Assert.Equal("Manual test guide - a11y-poc", await ui.EvalAsync("document.title"));
        Assert.Contains("Showing 55 of 55 criteria for WCAG 2.2 level AA.", await ui.TextAsync("#criteria-count"));
        Assert.Contains("23 of the 55", await ui.TextAsync("#coverage-summary"));
        Assert.Contains("1.1.1 Non-text Content (level A, WCAG 2.0)", await ui.TextAsync("#criteria article:first-child h3"));
        await AssertAccessibleAsync(ui, "the guide, all criteria");

        // Only the criteria that no automatic rule touches.
        await ui.FillAsync("#guide-filter", "manual");
        await ui.WaitUntilAsync("document.querySelectorAll('#criteria article').length === 32");
        Assert.Contains("Showing 32 of 55", await ui.TextAsync("#criteria-count"));
        await AssertAccessibleAsync(ui, "the guide, only the criteria to check by hand");

        // Another target brings another list, and the standard's own numbers.
        await ui.FillAsync("#guide-filter", "all");
        await ui.FillAsync("#guide-version", "2.0");
        await ui.WaitUntilAsync("document.querySelectorAll('#criteria article').length === 38");
        await ui.FillAsync("#guide-level", "AAA");
        await ui.WaitUntilAsync("document.getElementById('criteria-count').textContent.includes('WCAG 2.0 level AAA')");
        Assert.Contains("are not written in this guide yet", await ui.TextAsync("#aaa-note"));
        await AssertAccessibleAsync(ui, "the guide for triple A");

        // The address can say which target to show.
        await ui.GoToAsync(origin + "/guide?version=2.1&level=A");
        await ui.WaitUntilAsync("document.querySelectorAll('#criteria article').length === 30");
        Assert.Equal("2.1", await ui.EvalAsync("document.getElementById('guide-version').value"));
        Assert.Equal("A", await ui.EvalAsync("document.getElementById('guide-level').value"));
    }

    [BrowserFact]
    public async Task TheGuidePage_SendsYouToSignInWithoutASession()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        var origin = api.Client.BaseAddress!.ToString().TrimEnd('/');
        await using var ui = await UiBrowser.StartAsync();

        await ui.GoToAsync(origin + "/guide");
        await ui.WaitUntilAsync("location.pathname === '/'");
    }

    [BrowserFact]
    public async Task TheLevelChosenInTheForm_ReachesTheScan()
    {
        var runner = new FakeRunner();
        await using var api = await ApiFixture.StartAsync(runner);
        await using var ui = await SignedInAsync(api);

        Assert.Equal("2.2", await ui.EvalAsync("document.getElementById('wcag-version').value"));   // the defaults
        Assert.Equal("AA", await ui.EvalAsync("document.getElementById('wcag-level').value"));
        await AssertAccessibleAsync(ui, "the form with the level choice");

        await ui.FillAsync("#page-url-1", "https://93.184.216.34/");
        await ui.FillAsync("#wcag-version", "2.1");
        await ui.FillAsync("#wcag-level", "A");
        await ui.ClickAsync("#best-practice");
        await ui.ClickAsync("#start");
        await ui.WaitUntilAsync("location.pathname === '/scan' && !document.getElementById('results').hidden");

        var config = Assert.Single(runner.Calls);
        Assert.Equal(new WcagTarget("2.1", "A"), config.Target);
        Assert.Equal(new[] { "wcag2a", "wcag21a", "best-practice" }, config.Tags);
    }

    private static async Task AssertAccessibleAsync(UiBrowser ui, string state)
    {
        var problems = await ui.AxeProblemsAsync();
        Assert.True(problems.Length == 0, $"Accessibility problems in the state '{state}':\n{problems}");
    }
}
