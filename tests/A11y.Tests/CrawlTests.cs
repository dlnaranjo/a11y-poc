using System.Net;
using System.Net.Sockets;
using System.Text;
using A11y.Api;
using A11y.Core.Analysis;
using A11y.Core.Crawling;
using A11y.Core.Models;
using A11y.Scanner;
using A11y.Scanner.Crawling;

namespace A11y.Tests;

public class CrawlUrlTests
{
    [Theory]
    [InlineData("https://Example.com:443/a#top", "https://example.com/a")]
    [InlineData("http://example.com:80/a?x=1#y", "http://example.com/a?x=1")]
    [InlineData("https://example.com:8443/a", "https://example.com:8443/a")]
    [InlineData("https://example.com/", "https://example.com/")]
    public void Normalize_DropsTheFragmentAndTheDefaultPort_ButKeepsTheQuery(string input, string expected) =>
        Assert.Equal(expected, CrawlUrl.Normalize(new Uri(input)));

    [Theory]
    [InlineData("https://example.com/a", "https://example.com")]
    [InlineData("HTTPS://EXAMPLE.com:443/a", "https://example.com")]
    [InlineData("http://example.com:8080/a", "http://example.com:8080")]
    [InlineData("file:///C:/site/a.html", "file://")]
    public void Origin_IsSchemeHostAndPort(string input, string expected) =>
        Assert.Equal(expected, CrawlUrl.Origin(new Uri(input)));

    [Theory]
    [InlineData("mailto:someone@example.com")]
    [InlineData("javascript:void(0)")]
    [InlineData("ftp://example.com/file")]
    [InlineData("/relative/path")]
    [InlineData("")]
    [InlineData(null)]
    public void Parse_AcceptsOnlyAbsoluteWebAndFileAddresses(string? input) => Assert.Null(CrawlUrl.Parse(input));

    [Fact]
    public void TemplateKey_TreatsIdsAsTheSameKindOfPage()
    {
        var one = CrawlUrl.TemplateKey(new Uri("https://shop.example/product/123"));
        var other = CrawlUrl.TemplateKey(new Uri("https://shop.example/product/98765"));
        var guid = CrawlUrl.TemplateKey(new Uri("https://shop.example/product/3f2504e0-4f89-11d3-9a0c-0305e82c3301"));
        var hex = CrawlUrl.TemplateKey(new Uri("https://shop.example/product/a1b2c3d4e5f6"));
        var different = CrawlUrl.TemplateKey(new Uri("https://shop.example/cart"));
        var word = CrawlUrl.TemplateKey(new Uri("https://shop.example/product/shoes"));

        Assert.Equal(one, other);
        Assert.Equal(one, guid);
        Assert.Equal(one, hex);
        Assert.NotEqual(one, different);
        Assert.NotEqual(one, word);   // a name is not an id
    }

    [Fact]
    public void TemplateKey_UsesTheNamesOfTheQueryNotItsValues_AndNotItsOrder()
    {
        var first = CrawlUrl.TemplateKey(new Uri("https://x.example/list?page=2&sort=name"));
        var second = CrawlUrl.TemplateKey(new Uri("https://x.example/list?sort=price&page=7"));
        var other = CrawlUrl.TemplateKey(new Uri("https://x.example/list?q=shoes"));

        Assert.Equal(first, second);
        Assert.NotEqual(first, other);
    }

    [Theory]
    [InlineData("https://x.example/news/today.html?lang=es", false, "/news/today.html?lang=es")]
    [InlineData("https://other.example/a", true, "other.example/a")]
    [InlineData("https://x.example", false, "/")]
    public void DisplayName_IsThePathAndQuery_WithTheHostOnlyWhenAsked(string input, bool host, string expected) =>
        Assert.Equal(expected, CrawlUrl.DisplayName(new Uri(input), host));

    [Fact]
    public void DisplayName_IsShortened()
    {
        var name = CrawlUrl.DisplayName(new Uri("https://x.example/" + new string('a', 300)), false);

        Assert.Equal(100, name.Length);
        Assert.EndsWith("…", name);
    }
}

public class RobotsTxtTests
{
    private const string Agent = "a11ypoc";

    [Fact]
    public void WithoutAnyRule_EverythingIsAllowed()
    {
        Assert.True(RobotsTxt.Parse("", Agent).IsAllowed("/anything"));
        Assert.True(RobotsTxt.AllowAll.IsAllowed("/anything"));
    }

    [Fact]
    public void DisallowAll_RefusesEverything() => Assert.False(RobotsTxt.DisallowAll.IsAllowed("/"));

    [Fact]
    public void AGroupForEveryCrawler_Applies_WhenNoGroupNamesUs()
    {
        var robots = RobotsTxt.Parse("User-agent: *\nDisallow: /private/", Agent);

        Assert.False(robots.IsAllowed("/private/data"));
        Assert.True(robots.IsAllowed("/public"));
    }

    [Fact]
    public void TheGroupThatNamesUs_WinsOverTheGroupForEveryone()
    {
        var robots = RobotsTxt.Parse("User-agent: *\nDisallow: /\n\nUser-agent: A11yPoc\nDisallow: /admin", Agent);

        Assert.True(robots.IsAllowed("/page"));
        Assert.False(robots.IsAllowed("/admin/users"));
    }

    [Fact]
    public void ARuleForAnotherCrawler_DoesNotApplyToUs()
    {
        var robots = RobotsTxt.Parse("User-agent: Googlebot\nDisallow: /", Agent);

        Assert.True(robots.IsAllowed("/page"));
    }

    [Fact]
    public void SeveralUserAgentLinesInARow_ShareTheRulesThatFollow()
    {
        var robots = RobotsTxt.Parse("User-agent: Googlebot\nUser-agent: A11yPoc\nDisallow: /shared", Agent);

        Assert.False(robots.IsAllowed("/shared/x"));
    }

    [Fact]
    public void TheLongestMatchingRuleDecides_AndAllowWinsATie()
    {
        var robots = RobotsTxt.Parse("User-agent: *\nDisallow: /docs/\nAllow: /docs/public/\nDisallow: /same\nAllow: /same", Agent);

        Assert.False(robots.IsAllowed("/docs/secret"));
        Assert.True(robots.IsAllowed("/docs/public/a"));
        Assert.True(robots.IsAllowed("/same"));
    }

    [Fact]
    public void AStarMatchesAnything_AndADollarEndsTheAddress()
    {
        var robots = RobotsTxt.Parse("User-agent: *\nDisallow: /*.pdf$\nDisallow: /tmp*cache", Agent);

        Assert.False(robots.IsAllowed("/files/report.pdf"));
        Assert.True(robots.IsAllowed("/files/report.pdf?download=1"));   // the dollar means the address ends there
        Assert.False(robots.IsAllowed("/tmp/old-cache"));
        Assert.True(robots.IsAllowed("/tmp/fresh"));
    }

    [Fact]
    public void AnEmptyDisallow_ForbidsNothing() => Assert.True(RobotsTxt.Parse("User-agent: *\nDisallow:", Agent).IsAllowed("/anything"));

    [Fact]
    public void CommentsAndBlankLinesAndOddCasing_AreIgnored()
    {
        var robots = RobotsTxt.Parse("# a comment\r\nUSER-AGENT: *   # everyone\r\n\r\nDISALLOW: /x # not this\r\n", Agent);

        Assert.False(robots.IsAllowed("/x/y"));
        Assert.True(robots.IsAllowed("/y"));
    }

    [Fact]
    public void QueryStringsAreMatchedToo() =>
        Assert.False(RobotsTxt.Parse("User-agent: *\nDisallow: /search?", Agent).IsAllowed("/search?q=shoes"));

    [Fact]
    public void ACrawlDelay_IsReadFromTheChosenGroup()
    {
        var robots = RobotsTxt.Parse("User-agent: *\nCrawl-delay: 3\n\nUser-agent: A11yPoc\nCrawl-delay: 1.5", Agent);

        Assert.Equal(TimeSpan.FromSeconds(1.5), robots.CrawlDelay);
        Assert.Equal(TimeSpan.FromSeconds(3), RobotsTxt.Parse("User-agent: *\nCrawl-delay: 3", Agent).CrawlDelay);
        Assert.Null(RobotsTxt.Parse("User-agent: *\nCrawl-delay: soon", Agent).CrawlDelay);
        Assert.Null(RobotsTxt.AllowAll.CrawlDelay);
    }
}

public class CrawlFrontierTests
{
    private const string Site = "https://shop.example";

    private static CrawlFrontier NewFrontier(CrawlSpec? spec = null, RobotsTxt? robots = null, params string[] origins) =>
        new(spec ?? new CrawlSpec(), origins.Length == 0 ? new[] { Site } : origins, _ => robots ?? RobotsTxt.AllowAll);

    private static List<string> Drain(CrawlFrontier frontier)
    {
        var urls = new List<string>();
        while (frontier.TryDequeue(out var item))
        {
            urls.Add(item.Page.Url);
        }

        return urls;
    }

    [Fact]
    public void OnlyLinksOnTheSameSiteAreFollowed_AndTheOtherSitesAreCounted()
    {
        var frontier = NewFrontier();

        var added = frontier.Offer(new[] { Site + "/a", "https://other.example/b", "http://shop.example/c", "https://sub.shop.example/d", Site + ":8443/e" }, 0, "Home");

        Assert.Equal(1, added);
        Assert.Equal(new[] { Site + "/a" }, Drain(frontier));
        Assert.Equal(4, frontier.Skipped["another site"]);
    }

    [Fact]
    public void FilesAreNotPages()
    {
        var frontier = NewFrontier();

        frontier.Offer(new[] { Site + "/report.PDF", Site + "/logo.png", Site + "/a.zip", Site + "/feed.xml", Site + "/page.html", Site + "/v1.2/overview" }, 0, "Home");

        Assert.Equal(new[] { Site + "/page.html", Site + "/v1.2/overview" }, Drain(frontier));
        Assert.Equal(4, frontier.Skipped["a file, not a page"]);
    }

    [Theory]
    [InlineData("/logout")]
    [InlineData("/account/sign-out")]
    [InlineData("/signout?next=/")]
    [InlineData("/items/42/delete")]
    [InlineData("/newsletter/unsubscribe/abc")]
    [InlineData("/Log-Out")]
    public void LinksThatDoSomething_AreNeverFollowed(string path)
    {
        var frontier = NewFrontier();

        frontier.Offer(new[] { Site + path }, 0, "Home");

        Assert.Empty(Drain(frontier));
        Assert.Equal(1, frontier.Skipped["an action (sign out, delete)"]);
    }

    [Theory]
    [InlineData("/blog")]
    [InlineData("/catalog/removed-items-list")]   // contains the letters but is not the action
    [InlineData("/logos")]
    public void OrdinaryPaths_AreNotMistakenForActions(string path)
    {
        var frontier = NewFrontier();

        frontier.Offer(new[] { Site + path }, 0, "Home");

        Assert.Single(Drain(frontier));
    }

    [Fact]
    public void ExcludedPathsAndEverythingUnderThem_AreLeftOut()
    {
        var frontier = NewFrontier(new CrawlSpec { ExcludePaths = { "/admin", "/Cart" } });

        frontier.Offer(new[] { Site + "/admin", Site + "/admin/users", Site + "/cart/checkout", Site + "/administrator-guide", Site + "/home" }, 0, "Home");

        // "/administrator-guide" begins with "/admin", so it is excluded too: a path is a beginning, as the form says.
        Assert.Equal(new[] { Site + "/home" }, Drain(frontier));
        Assert.Equal(4, frontier.Skipped["excluded by the client"]);
    }

    [Fact]
    public void ThePageThatIsAlreadyKnown_IsNotQueuedAgain_AndNeitherIsItsFragmentVariant()
    {
        var frontier = NewFrontier();
        frontier.AddSeed(new Uri(Site + "/"));

        var first = frontier.Offer(new[] { Site + "/", Site + "/#top", Site + "/a", Site + "/a#section", Site + "/a" }, 0, "Home");

        Assert.Equal(1, first);
        Assert.Equal(new[] { Site + "/a" }, Drain(frontier));
        Assert.Equal(0, frontier.Offer(new[] { Site + "/a" }, 1, "A"));
    }

    [Fact]
    public void AnAddressThatARedirectEndedOn_CanBeMarkedAsScanned()
    {
        var frontier = NewFrontier();
        frontier.MarkSeen(new Uri(Site + "/landing"));

        Assert.Equal(0, frontier.Offer(new[] { Site + "/landing" }, 0, "Home"));
    }

    [Fact]
    public void LinksBeyondTheDepth_AreNotFollowed()
    {
        var frontier = NewFrontier(new CrawlSpec { MaxDepth = 2 });

        Assert.Equal(1, frontier.Offer(new[] { Site + "/one" }, 0, "Home"));
        Assert.Equal(1, frontier.Offer(new[] { Site + "/two" }, 1, "One"));
        Assert.Equal(0, frontier.Offer(new[] { Site + "/three" }, 2, "Two"));
        Assert.Equal(1, frontier.Skipped["too many clicks from a listed page"]);
    }

    [Fact]
    public void TheDepthAndTheNameOfTheParent_TravelWithEachPage()
    {
        var frontier = NewFrontier();
        frontier.Offer(new[] { Site + "/one" }, 0, "Home");
        frontier.TryDequeue(out var one);
        frontier.Offer(new[] { Site + "/two" }, one!.Depth, one.Page.Name);
        frontier.TryDequeue(out var two);

        Assert.Equal(1, one.Depth);
        Assert.Equal("Home", one.FoundOn);
        Assert.Equal("/one", one.Page.Name);
        Assert.Equal(2, two!.Depth);
        Assert.Equal("/one", two.FoundOn);
    }

    [Fact]
    public void ARobotsRule_StopsTheCrawlFromQueueingThePage()
    {
        var robots = RobotsTxt.Parse("User-agent: *\nDisallow: /private/", "a11ypoc");
        var frontier = NewFrontier(robots: robots);

        frontier.Offer(new[] { Site + "/private/data", Site + "/public" }, 0, "Home");

        Assert.Equal(new[] { Site + "/public" }, Drain(frontier));
        Assert.Equal(1, frontier.Skipped["robots.txt asks crawlers not to visit it"]);
    }

    [Fact]
    public void OnlyAFewPagesOfTheSameKind_AreScanned_AndTheListedPagesCountInThat()
    {
        var frontier = NewFrontier(new CrawlSpec { MaxPagesPerTemplate = 2 });
        frontier.AddSeed(new Uri(Site + "/product/1"));

        frontier.Offer(new[] { Site + "/product/2", Site + "/product/3", Site + "/product/4", Site + "/about" }, 0, "Home");

        Assert.Equal(new[] { Site + "/product/2", Site + "/about" }, Drain(frontier));
        Assert.Equal(2, frontier.Skipped["another page of a kind already scanned"]);
    }

    [Fact]
    public void ThePageLimit_CountsTheListedPages_AndStopsTheCrawl()
    {
        var frontier = NewFrontier(new CrawlSpec { MaxPages = 3 });
        frontier.AddSeed(new Uri(Site + "/"));

        frontier.Offer(new[] { Site + "/a", Site + "/b", Site + "/c", Site + "/d" }, 0, "Home");

        Assert.Equal(new[] { Site + "/a", Site + "/b" }, Drain(frontier));
        Assert.Equal(3, frontier.Scheduled);
        Assert.Equal(2, frontier.Skipped["page limit reached"]);
    }

    [Fact]
    public void WhenAskedToStayInTheFolder_OnlyAddressesInsideTheFolderOfAListedPageAreFollowed()
    {
        var frontier = NewFrontier(new CrawlSpec { StayInFolder = true });
        frontier.AddSeed(new Uri(Site + "/docs/guide/start.html"));

        frontier.Offer(new[]
        {
            Site + "/docs/guide/a", Site + "/docs/guide/sub/b", Site + "/docs/other", Site + "/about", Site + "/docs/guide", Site + "/DOCS/GUIDE/c",
        }, 0, "Start");

        Assert.Equal(new[] { Site + "/docs/guide/a", Site + "/docs/guide/sub/b", Site + "/DOCS/GUIDE/c" }, Drain(frontier));
        Assert.Equal(3, frontier.Skipped["outside the folder of the listed pages"]);
    }

    [Fact]
    public void EveryListedPage_OpensItsOwnFolder_AndARootPageOpensTheWholeSite()
    {
        var narrow = NewFrontier(new CrawlSpec { StayInFolder = true });
        narrow.AddSeed(new Uri(Site + "/docs/a.html"));
        narrow.AddSeed(new Uri(Site + "/blog/b.html"));
        narrow.Offer(new[] { Site + "/docs/x", Site + "/blog/y", Site + "/shop/z" }, 0, "A");
        Assert.Equal(new[] { Site + "/docs/x", Site + "/blog/y" }, Drain(narrow));

        var wide = NewFrontier(new CrawlSpec { StayInFolder = true });
        wide.AddSeed(new Uri(Site + "/"));
        wide.Offer(new[] { Site + "/docs/x", Site + "/shop/z" }, 0, "Home");
        Assert.Equal(2, Drain(wide).Count);
    }

    [Fact]
    public void WithoutThatOption_TheWholeSiteIsOpen()
    {
        var frontier = NewFrontier();
        frontier.AddSeed(new Uri(Site + "/docs/guide/start.html"));

        frontier.Offer(new[] { Site + "/about", Site + "/docs/guide/a" }, 0, "Start");

        Assert.Equal(2, Drain(frontier).Count);
    }

    [Fact]
    public void TheFolderOfTheAddressAListedPageRedirectedTo_CountsToo()
    {
        var frontier = NewFrontier(new CrawlSpec { StayInFolder = true });
        frontier.AddSeed(new Uri(Site + "/old/start"));
        frontier.AllowFolderOf(new Uri(Site + "/new/home/index.html"));

        frontier.Offer(new[] { Site + "/new/home/a", Site + "/new/other" }, 0, "Start");

        Assert.Equal(new[] { Site + "/new/home/a" }, Drain(frontier));
    }

    [Fact]
    public void ASecondSite_CanBeAllowed_AndItsPagesAreNamedWithTheHost()
    {
        var frontier = NewFrontier();
        frontier.AllowOrigin("https://www.shop.example");

        frontier.Offer(new[] { "https://www.shop.example/a", Site + "/b" }, 0, "Home");
        frontier.TryDequeue(out var first);
        frontier.TryDequeue(out var second);

        Assert.Equal("www.shop.example/a", first!.Page.Name);
        Assert.Equal("/b", second!.Page.Name);
        Assert.True(frontier.IsAllowedOrigin("https://www.shop.example"));
        Assert.False(frontier.IsAllowedOrigin("https://evil.example"));
    }

    [Fact]
    public void LinksThatAreNotWebAddresses_AreCountedAndIgnored()
    {
        var frontier = NewFrontier();

        frontier.Offer(new[] { "mailto:a@b.c", "javascript:void(0)", "" }, 0, "Home");

        Assert.Empty(Drain(frontier));
        Assert.Equal(3, frontier.Skipped["not a web page address"]);
    }

    [Fact]
    public void TheHasPendingFlag_FollowsTheQueue()
    {
        var frontier = NewFrontier();
        Assert.False(frontier.HasPending);

        frontier.Offer(new[] { Site + "/a" }, 0, "Home");
        Assert.True(frontier.HasPending);

        frontier.TryDequeue(out _);
        Assert.False(frontier.HasPending);
    }
}

public class CrawlSettingsTests
{
    private static ScanRequest Request(int pages = 1, ScanRequest.CrawlRequest? crawl = null) => new()
    {
        Pages = Enumerable.Range(1, pages).Select(n => new PageSpec { Name = $"P{n}", Url = $"https://93.184.216.34/{n}" }).ToList(),
        Crawl = crawl,
    };

    [Fact]
    public void ARequestWithoutCrawl_StaysAsItWas()
    {
        var options = new ApiOptions();

        Assert.Null(Request().Validate(options));
        Assert.Null(Request().ToConfig(options).Crawl);
    }

    [Fact]
    public void TheDefaults_AreTwentyPagesTwoClicksTwoOfAKind_AndATimeBudgetBelowTheLimit()
    {
        var options = new ApiOptions { MaxScanSeconds = 600 };

        var spec = Request(crawl: new ScanRequest.CrawlRequest()).ToConfig(options).Crawl!;

        Assert.Equal(20, spec.MaxPages);
        Assert.Equal(2, spec.MaxDepth);
        Assert.Equal(2, spec.MaxPagesPerTemplate);
        Assert.Empty(spec.ExcludePaths);
        Assert.False(spec.StayInFolder);
        Assert.Equal(540, spec.TimeBudgetSeconds);
    }

    [Fact]
    public void StayingInTheFolder_IsAChoiceOfTheClient()
    {
        var spec = Request(crawl: new ScanRequest.CrawlRequest { StayInFolder = true }).ToConfig(new ApiOptions()).Crawl!;

        Assert.True(spec.StayInFolder);
    }

    [Fact]
    public void TheDefaultPageLimit_NeverGoesBelowTheListedPagesNorAboveTheServiceLimit()
    {
        Assert.Equal(20, Request(20, new ScanRequest.CrawlRequest()).ToConfig(new ApiOptions { MaxPages = 20 }).Crawl!.MaxPages);
        Assert.Equal(8, Request(1, new ScanRequest.CrawlRequest()).ToConfig(new ApiOptions { MaxCrawlPages = 8 }).Crawl!.MaxPages);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    [InlineData(-3)]
    public void APageLimitOutsideTheRange_IsRefused(int maxPages) =>
        Assert.Contains("maxPages", Request(crawl: new ScanRequest.CrawlRequest { MaxPages = maxPages }).Validate(new ApiOptions()));

    [Fact]
    public void ThePageLimit_CannotBeBelowTheNumberOfListedPages() =>
        Assert.Contains("maxPages", Request(3, new ScanRequest.CrawlRequest { MaxPages = 2 }).Validate(new ApiOptions()));

    [Fact]
    public void ThePageLimit_CanBeRaisedByTheOperator()
    {
        var options = new ApiOptions { MaxCrawlPages = 100 };

        Assert.Null(Request(crawl: new ScanRequest.CrawlRequest { MaxPages = 100 }).Validate(options));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void ADepthOutsideTheRange_IsRefused(int depth) =>
        Assert.Contains("maxDepth", Request(crawl: new ScanRequest.CrawlRequest { MaxDepth = depth }).Validate(new ApiOptions()));

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public void AKindLimitOutsideTheRange_IsRefused(int limit) =>
        Assert.Contains("maxPagesPerTemplate", Request(crawl: new ScanRequest.CrawlRequest { MaxPagesPerTemplate = limit }).Validate(new ApiOptions()));

    [Theory]
    [InlineData("admin")]
    [InlineData("")]
    [InlineData("http://evil.example/")]
    public void AnExcludedPath_MustStartWithASlash(string path) =>
        Assert.Contains("excludePaths", Request(crawl: new ScanRequest.CrawlRequest { ExcludePaths = new List<string> { path } }).Validate(new ApiOptions()));

    [Fact]
    public void TooManyExcludedPaths_AreRefused()
    {
        var paths = Enumerable.Range(1, 21).Select(n => $"/p{n}").ToList();

        Assert.Contains("excludePaths", Request(crawl: new ScanRequest.CrawlRequest { ExcludePaths = paths }).Validate(new ApiOptions()));
    }

    [Fact]
    public void AValidCrawl_IsPassedToTheScanConfig()
    {
        var crawl = new ScanRequest.CrawlRequest { MaxPages = 12, MaxDepth = 3, MaxPagesPerTemplate = 4, ExcludePaths = new List<string> { "/admin" } };

        var config = Request(2, crawl).ToConfig(new ApiOptions());

        Assert.Null(Request(2, crawl).Validate(new ApiOptions()));
        Assert.Equal(12, config.Crawl!.MaxPages);
        Assert.Equal(3, config.Crawl.MaxDepth);
        Assert.Equal(4, config.Crawl.MaxPagesPerTemplate);
        Assert.Equal(new[] { "/admin" }, config.Crawl.ExcludePaths);
    }

    [Fact]
    public void TheNameOfTheScanner_ComesFromTheOperatorAndReachesTheBrowserSettings()
    {
        var options = new ApiOptions { UserAgentSuffix = "A11yPoc/0.1 (+mailto:audits@company.example)" };

        Assert.Equal("A11yPoc/0.1 (+mailto:audits@company.example)", Request().ToConfig(options).Browser.UserAgentSuffix);
        Assert.Equal("A11yPoc/0.1", new BrowserSpec().UserAgentSuffix);
    }

    [Fact]
    public void TheConfigOfACrawl_IsCheckedWhenLoaded()
    {
        var config = new ScanConfig { Pages = { new PageSpec { Name = "A", Url = "https://example.com/" } }, Crawl = new CrawlSpec { MaxDepth = 9 } };

        Assert.Throws<InvalidOperationException>(config.Validate);
        config.Crawl.MaxDepth = 2;
        config.Crawl.MaxPages = 0;
        Assert.Throws<InvalidOperationException>(config.Validate);
        config.Crawl.MaxPages = 5;
        config.Validate();
    }

    [Fact]
    public async Task ThroughTheApi_ACrawlRequestReachesTheRunner_AndABadOneIsRefusedWithNothingRunning()
    {
        var runner = new FakeRunner();
        await using var api = await ApiFixture.StartAsync(runner);

        var bad = await api.Client.PostAsync("/api/scans", ApiFixture.Json(new
        {
            pages = new[] { new { name = "Home", url = "https://93.184.216.34/" } },
            crawl = new { maxDepth = 9 },
        }));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Empty(runner.Calls);

        var id = (await api.PostScanAsync(new
        {
            pages = new[] { new { name = "Home", url = "https://93.184.216.34/" } },
            crawl = new { maxPages = 6, maxDepth = 3, excludePaths = new[] { "/admin" } },
        })).GetProperty("id").GetString()!;
        await api.WaitForAsync(id, "completed");

        var crawl = Assert.Single(runner.Calls).Crawl!;
        Assert.Equal(6, crawl.MaxPages);
        Assert.Equal(3, crawl.MaxDepth);
        Assert.Equal(new[] { "/admin" }, crawl.ExcludePaths);
    }

    [Fact]
    public void ThePagesOfACrawl_RememberWhereTheyWereFound()
    {
        var pages = new[]
        {
            TestData.Page("Home", "https://x.example/", Array.Empty<RawRule>()),
            TestData.Page("/a", "https://x.example/a", Array.Empty<RawRule>()) with { Depth = 1, FoundOn = "Home" },
        };

        var scan = ScanAggregator.Build("crawl", DateTimeOffset.UtcNow, new[] { "wcag2a" }, pages);

        Assert.Equal(0, scan.Pages[0].Depth);
        Assert.Null(scan.Pages[0].FoundOn);
        Assert.Equal(1, scan.Pages[1].Depth);
        Assert.Equal("Home", scan.Pages[1].FoundOn);
    }
}

/// <summary>A small web site for the tests: it answers what it is told to, and remembers who asked for what.</summary>
internal sealed class TestSite : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly Task _loop;
    private readonly object _lock = new();
    private readonly List<(string Path, string UserAgent)> _requests = new();

    public sealed record Reply(int Status, string ContentType, string Body, string? Location = null, string? SetCookie = null);

    private TestSite(int port, bool alsoLocalhost)
    {
        Port = port;
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        if (alsoLocalhost)
        {
            _listener.Prefixes.Add($"http://localhost:{port}/");
        }

        _listener.Start();
        _loop = Task.Run(Serve);
    }

    public int Port { get; }

    public string Origin => $"http://127.0.0.1:{Port}";

    public Dictionary<string, Reply> Routes { get; } = new(StringComparer.Ordinal);

    /// <summary>Asked first, with the request (host, path and cookies). Answers null to leave the request to <see cref="Routes"/>.</summary>
    public Func<HttpListenerRequest, Reply?>? Handler { get; set; }

    public IReadOnlyList<(string Path, string UserAgent)> Requests
    {
        get
        {
            lock (_lock)
            {
                return _requests.ToList();
            }
        }
    }

    public static TestSite Start(bool alsoLocalhost = false)
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return new TestSite(port, alsoLocalhost);
    }

    public static string Page(string title, params string[] links) =>
        "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>" + title + "</title></head><body><main><h1>" + title + "</h1>"
        + string.Join("", links.Select(link => $"<p><a href=\"{link}\">link to {link}</a></p>")) + "</main></body></html>";

    public void Html(string path, string title, params string[] links) =>
        Routes[path] = new Reply(200, "text/html; charset=utf-8", Page(title, links));

    private async Task Serve()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception error) when (error is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            var path = context.Request.Url!.AbsolutePath;
            lock (_lock)
            {
                _requests.Add((path, context.Request.UserAgent ?? ""));
            }

            var reply = Handler?.Invoke(context.Request);
            if (reply is null)
            {
                Routes.TryGetValue(path, out reply);
            }

            reply ??= new Reply(404, "text/plain", "not found");
            context.Response.StatusCode = reply.Status;
            context.Response.ContentType = reply.ContentType;
            if (reply.Location is not null)
            {
                context.Response.RedirectLocation = reply.Location;
            }

            if (reply.SetCookie is not null)
            {
                context.Response.Headers.Add("Set-Cookie", reply.SetCookie);
            }

            var bytes = Encoding.UTF8.GetBytes(reply.Body);
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _listener.Stop();
        _listener.Close();
        await _loop;
    }
}

public class RobotsFetcherTests
{
    private const string Agent = "a11ypoc";

    private static Task<RobotsTxt> Fetch(TestSite site, Func<Uri, bool>? mayFollow = null) =>
        RobotsFetcher.FetchAsync(site.Origin, "Test/1.0 A11yPoc/0.1", Agent, mayFollow ?? (_ => true), CancellationToken.None);

    [Fact]
    public async Task ARobotsFile_IsReadAndParsed_AndTheSiteSeesWhoAsked()
    {
        await using var site = TestSite.Start();
        site.Routes["/robots.txt"] = new TestSite.Reply(200, "text/plain", "User-agent: A11yPoc\nDisallow: /x\nCrawl-delay: 2");

        var robots = await Fetch(site);

        Assert.False(robots.IsAllowed("/x/y"));
        Assert.True(robots.IsAllowed("/z"));
        Assert.Equal(TimeSpan.FromSeconds(2), robots.CrawlDelay);
        Assert.Contains("A11yPoc/0.1", site.Requests.Single(r => r.Path == "/robots.txt").UserAgent);
    }

    [Fact]
    public async Task ASiteWithoutRobots_AllowsEverything()
    {
        await using var site = TestSite.Start();

        var robots = await Fetch(site);

        Assert.True(robots.IsAllowed("/anything"));
    }

    [Fact]
    public async Task AServerThatFails_MeansNothingIsVisited()
    {
        await using var site = TestSite.Start();
        site.Routes["/robots.txt"] = new TestSite.Reply(503, "text/plain", "busy");

        Assert.False((await Fetch(site)).IsAllowed("/anything"));
    }

    [Fact]
    public async Task ARedirectOnTheSameSite_IsFollowed()
    {
        await using var site = TestSite.Start();
        site.Routes["/robots.txt"] = new TestSite.Reply(301, "text/plain", "", "/real-robots.txt");
        site.Routes["/real-robots.txt"] = new TestSite.Reply(200, "text/plain", "User-agent: *\nDisallow: /hidden");

        var robots = await Fetch(site);

        Assert.False(robots.IsAllowed("/hidden"));
        Assert.True(robots.IsAllowed("/shown"));
    }

    [Fact]
    public async Task ARedirectToASiteThatWasNotAskedFor_IsNotFollowed_AndNothingIsVisited()
    {
        await using var site = TestSite.Start();
        site.Routes["/robots.txt"] = new TestSite.Reply(302, "text/plain", "", "http://169.254.169.254/latest/meta-data/");
        var asked = new List<Uri>();

        var robots = await Fetch(site, target =>
        {
            asked.Add(target);
            return false;
        });

        Assert.False(robots.IsAllowed("/anything"));
        Assert.Equal("169.254.169.254", Assert.Single(asked).Host);
    }

    [Fact]
    public async Task ARedirectLoop_EndsAndRefusesEverything()
    {
        await using var site = TestSite.Start();
        site.Routes["/robots.txt"] = new TestSite.Reply(302, "text/plain", "", "/robots.txt");

        Assert.False((await Fetch(site)).IsAllowed("/anything"));
    }

    [Fact]
    public async Task FileAddresses_HaveNoRobots()
    {
        var robots = await RobotsFetcher.FetchAsync("file://", "x", Agent, _ => true, CancellationToken.None);

        Assert.True(robots.IsAllowed("/anything"));
    }
}

/// <summary>The crawl with a real browser, against a small real site.</summary>
public class CrawlBrowserTests
{
    private static ScanConfig Config(string url, string name = "Home", Action<CrawlSpec>? tune = null)
    {
        var config = new ScanConfig();
        config.Browser.Channel = "";
        config.Browser.SettleMs = 100;
        config.Browser.TimeoutMs = 20000;
        config.DelayMs = 0;
        config.Pages.Add(new PageSpec { Name = name, Url = url });
        config.Crawl = new CrawlSpec();
        tune?.Invoke(config.Crawl);
        return config;
    }

    private static TestSite Shop(string? robots = null)
    {
        var site = TestSite.Start(alsoLocalhost: true);
        site.Html("/", "Shop", "/a", "/b", "/private/secret", "/logout", "/files/report.pdf", "mailto:someone@example.com",
            "http://example.invalid/away", "/news/1", "/news/2", "/news/3", "/#top", "/a#section", "javascript:void(0)");
        site.Html("/a", "A", "/c", "/");
        site.Html("/b", "B", "/d");
        site.Html("/c", "C", "/e");
        site.Html("/d", "D");
        site.Html("/e", "E");
        site.Html("/news/1", "News 1");
        site.Html("/news/2", "News 2");
        site.Html("/news/3", "News 3");
        site.Html("/private/secret", "Secret");
        if (robots is not null)
        {
            site.Routes["/robots.txt"] = new TestSite.Reply(200, "text/plain", robots);
        }

        return site;
    }

    private static string[] Paths(IReadOnlyList<PageScan> pages) => pages.Select(page => new Uri(page.Url).AbsolutePath).ToArray();

    [BrowserFact]
    public async Task TheCrawl_FollowsTheLinksOfTheSameSite_NearestFirst_AndLeavesTheRestAlone()
    {
        await using var site = Shop("User-agent: *\nDisallow: /private/\n");

        var pages = await BrowserScanner.ScanAsync(Config(site.Origin + "/"));

        // Listed page first, then the pages it links to, then the pages those link to (two clicks, the default). Only two of the three
        // news pages are scanned: they are the same kind of page.
        Assert.Equal(new[] { "/", "/a", "/b", "/news/1", "/news/2", "/c", "/d" }, Paths(pages));
        Assert.All(pages, page => Assert.Null(page.Error));
        Assert.Equal(new[] { 0, 1, 1, 1, 1, 2, 2 }, pages.Select(page => page.Depth));
        Assert.Equal(new string?[] { null, "Home", "Home", "Home", "Home", "/a", "/b" }, pages.Select(page => page.FoundOn));
        Assert.Equal(new[] { "Home", "/a", "/b", "/news/1", "/news/2", "/c", "/d" }, pages.Select(page => page.Name));

        var asked = site.Requests.Select(r => r.Path).ToHashSet();
        Assert.DoesNotContain("/private/secret", asked);   // robots.txt
        Assert.DoesNotContain("/logout", asked);           // an action
        Assert.DoesNotContain("/files/report.pdf", asked); // a file
        Assert.DoesNotContain("/news/3", asked);           // one page too many of the same kind
        Assert.DoesNotContain("/e", asked);                // three clicks away
        Assert.Contains("/robots.txt", asked);
    }

    [BrowserFact]
    public async Task TheScannerIntroducesItself_ToTheSiteAndToItsRobotsFile()
    {
        await using var site = Shop();

        await BrowserScanner.ScanAsync(Config(site.Origin + "/", tune: spec => spec.MaxPages = 2));

        Assert.All(
            site.Requests.Where(r => r.Path is "/" or "/a" or "/robots.txt"),
            request => Assert.Contains("A11yPoc/0.1", request.UserAgent));
        // It is the browser's own agent with the scanner's name added, not a replacement.
        Assert.Contains(site.Requests, r => r.Path == "/" && (r.UserAgent.Contains("Chrome") || r.UserAgent.Contains("Edg")));
    }

    [BrowserFact]
    public async Task APageThatIsNotCrawled_IsStillScannedWhenItIsListed()
    {
        await using var site = Shop("User-agent: *\nDisallow: /\n");

        var pages = await BrowserScanner.ScanAsync(Config(site.Origin + "/"));

        // The client listed the page, so it is scanned; the site asks crawlers to stay away, so nothing is found by following links.
        Assert.Equal(new[] { "/" }, Paths(pages));
    }

    [BrowserFact]
    public async Task ARobotsFileThatCannotBeRead_StopsTheCrawlButNotTheListedPage()
    {
        await using var site = Shop();
        site.Routes["/robots.txt"] = new TestSite.Reply(500, "text/plain", "broken");

        var pages = await BrowserScanner.ScanAsync(Config(site.Origin + "/"));

        Assert.Equal(new[] { "/" }, Paths(pages));
    }

    [BrowserFact]
    public async Task ThePageLimit_StopsTheCrawl_AndTheDepthLimitToo()
    {
        await using var site = Shop();

        var limited = await BrowserScanner.ScanAsync(Config(site.Origin + "/", tune: spec => spec.MaxPages = 3));
        var shallow = await BrowserScanner.ScanAsync(Config(site.Origin + "/", tune: spec => spec.MaxDepth = 1));
        var deep = await BrowserScanner.ScanAsync(Config(site.Origin + "/", tune: spec => { spec.MaxDepth = 3; spec.MaxPagesPerTemplate = 5; spec.MaxPages = 20; }));

        Assert.Equal(new[] { "/", "/a", "/b" }, Paths(limited));
        Assert.DoesNotContain("/c", Paths(shallow));
        Assert.Contains("/e", Paths(deep));
        Assert.Contains("/news/3", Paths(deep));
    }

    [BrowserFact]
    public async Task ExcludedPaths_AreNotFollowed()
    {
        await using var site = Shop();

        var pages = await BrowserScanner.ScanAsync(Config(site.Origin + "/", tune: spec => spec.ExcludePaths.Add("/news")));

        Assert.DoesNotContain(Paths(pages), path => path.StartsWith("/news", StringComparison.Ordinal));
        Assert.Contains("/a", Paths(pages));
    }

    [BrowserFact]
    public async Task AListedPageThatRedirectsToAnotherName_StaysTheSitesOwnPage()
    {
        await using var site = Shop();
        site.Routes["/start"] = new TestSite.Reply(302, "text/plain", "", $"http://127.0.0.1:{site.Port}/");

        // The client wrote localhost; the page redirects to 127.0.0.1. For the client that is still the same site, so its links are followed.
        var pages = await BrowserScanner.ScanAsync(Config($"http://localhost:{site.Port}/start", tune: spec => spec.MaxPages = 3));

        Assert.True(pages.Count >= 2, "No page was found by following the links of the page that redirected.");
        Assert.All(pages, page => Assert.Null(page.Error));
        Assert.Contains("/a", Paths(pages));
    }

    [BrowserFact]
    public async Task StayingInTheFolder_KeepsTheCrawlInsideTheSectionOfTheListedPage()
    {
        await using var site = TestSite.Start();
        site.Html("/docs/guide/start.html", "Start", "/docs/guide/next.html", "/docs/other.html", "/", "/about");
        site.Html("/docs/guide/next.html", "Next", "/docs/guide/last.html", "/about");
        site.Html("/docs/guide/last.html", "Last");
        site.Html("/docs/other.html", "Other");
        site.Html("/", "Root", "/about");
        site.Html("/about", "About");

        var inside = await BrowserScanner.ScanAsync(Config(site.Origin + "/docs/guide/start.html", "Start", spec => spec.StayInFolder = true));
        var anywhere = await BrowserScanner.ScanAsync(Config(site.Origin + "/docs/guide/start.html", "Start"));

        Assert.Equal(new[] { "/docs/guide/start.html", "/docs/guide/next.html", "/docs/guide/last.html" }, Paths(inside));
        Assert.Contains("/about", Paths(anywhere));
        Assert.Contains("/docs/other.html", Paths(anywhere));
    }

    [BrowserFact]
    public async Task AFoundPageThatAnswersNotFound_DoesNotStopTheCrawl()
    {
        await using var site = Shop();
        site.Routes.Remove("/a");   // the link to /a now leads to a 404 answer, which the browser still shows

        var pages = await BrowserScanner.ScanAsync(Config(site.Origin + "/"));

        Assert.Contains("/b", Paths(pages));
        Assert.Contains("/d", Paths(pages));
    }

    [BrowserFact]
    public async Task WithoutACrawl_OnlyTheListedPagesAreScanned()
    {
        await using var site = Shop();
        var config = Config(site.Origin + "/");
        config.Crawl = null;

        var pages = await BrowserScanner.ScanAsync(config);

        Assert.Equal(new[] { "/" }, Paths(pages));
        Assert.DoesNotContain(site.Requests, r => r.Path == "/robots.txt");
    }

    [BrowserFact]
    public async Task TheCrawl_StopsStartingPages_WhenItsTimeBudgetEnds()
    {
        await using var site = Shop();
        var config = Config(site.Origin + "/", tune: spec => spec.TimeBudgetSeconds = 1);
        config.DelayMs = 1500;   // the first pause alone is longer than the budget

        var pages = await BrowserScanner.ScanAsync(config);

        Assert.Equal(new[] { "/" }, Paths(pages));
    }

    [BrowserFact]
    public async Task TheCrawledPages_AreAggregatedAsOneScan()
    {
        await using var site = Shop();
        site.Routes["/a"] = new TestSite.Reply(200, "text/html; charset=utf-8",
            "<!DOCTYPE html><html lang=\"en\"><head><title>A</title></head><body><main><img src=\"x.png\"><a href=\"/c\">c</a></main></body></html>");

        var config = Config(site.Origin + "/");
        var pages = await BrowserScanner.ScanAsync(config);
        var scan = ScanAggregator.Build("crawl", DateTimeOffset.UtcNow, config.Tags, pages);

        var imageAlt = Assert.Single(scan.Findings, finding => finding.RuleId == "image-alt");
        Assert.Equal("/a", imageAlt.Instances.Single().PageName);
        Assert.Equal(pages.Count, scan.Pages.Count);
    }
}
