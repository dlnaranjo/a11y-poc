using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using A11y.Api;
using A11y.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace A11y.Tests;

/// <summary>A runner that never opens a browser: it records what it was asked and answers with what the test says.</summary>
internal sealed class FakeRunner : IScanRunner
{
    private readonly Func<ScanConfig, Task<IReadOnlyList<PageScan>>> _answer;

    public FakeRunner(Func<ScanConfig, Task<IReadOnlyList<PageScan>>>? answer = null) =>
        _answer = answer ?? (_ => Task.FromResult<IReadOnlyList<PageScan>>(DefaultPages()));

    public List<ScanConfig> Calls { get; } = new();

    public static IReadOnlyList<PageScan> DefaultPages() => new[]
    {
        TestData.Page("Home", "https://93.184.216.34/", new[]
        {
            TestData.Rule("image-alt", "critical", 2, "wcag2a", "wcag111"),
            TestData.Rule("color-contrast", "serious", 1, "wcag2aa", "wcag143"),
        }),
    };

    public Task<IReadOnlyList<PageScan>> RunAsync(ScanConfig config, CancellationToken cancellationToken)
    {
        lock (Calls)
        {
            Calls.Add(config);
        }

        return _answer(config);
    }
}

internal sealed class ApiFixture : IAsyncDisposable
{
    public const string Key = "test-key-0123456789";

    private ApiFixture(WebApplication app, HttpClient client, string dataDir)
    {
        App = app;
        Client = client;
        DataDir = dataDir;
    }

    public WebApplication App { get; }

    public HttpClient Client { get; }

    public string DataDir { get; }

    public static async Task<ApiFixture> StartAsync(IScanRunner? runner = null, Action<ApiOptions>? configure = null)
    {
        var dataDir = Path.Combine(Path.GetTempPath(), $"a11y-api-test-{Guid.NewGuid():N}");
        var options = new ApiOptions { ApiKey = Key, DataDir = dataDir, BrowserChannel = "operator-choice", DelayMs = 0 };
        configure?.Invoke(options);

        var app = ApiHost.Create(options, runner);
        app.Urls.Add("http://127.0.0.1:0");
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

        var client = new HttpClient { BaseAddress = new Uri(address) };
        client.DefaultRequestHeaders.Add("X-Api-Key", Key);
        return new ApiFixture(app, client, dataDir);
    }

    public static StringContent Json(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    public static object Request(string name = "Shop", string url = "https://93.184.216.34/") =>
        new { name, pages = new[] { new { name = "Home", url } } };

    public async Task<JsonElement> PostScanAsync(object? body = null)
    {
        var response = await Client.PostAsync("/api/scans", Json(body ?? Request()));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    public async Task<JsonElement> GetScanAsync(string id) => await Client.GetFromJsonAsync<JsonElement>($"/api/scans/{id}");

    public async Task<JsonElement> WaitForAsync(string id, string status, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            var scan = await GetScanAsync(id);
            var current = scan.GetProperty("status").GetString();
            if (current == status)
            {
                return scan;
            }

            if (current == "failed" && status != "failed")
            {
                Assert.Fail($"The scan failed: {scan.GetProperty("error").GetString()}");
            }

            await Task.Delay(50);
        }

        Assert.Fail($"The scan did not reach '{status}' in {seconds} seconds.");
        return default;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await App.StopAsync();
        await App.DisposeAsync();
        try
        {
            Directory.Delete(DataDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

public class ApiTests
{
    [Fact]
    public async Task Health_NeedsNoKey()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        using var anonymous = new HttpClient { BaseAddress = api.Client.BaseAddress };

        var response = await anonymous.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-key")]
    [InlineData("test-key-0123456780")]   // same length, one character different
    public async Task WithoutTheRightKey_EveryScanEndpointIsRefused(string? key)
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        using var client = new HttpClient { BaseAddress = api.Client.BaseAddress };
        if (key is not null)
        {
            client.DefaultRequestHeaders.Add("X-Api-Key", key);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/scans", ApiFixture.Json(ApiFixture.Request()))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/scans/abc")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/scans/abc/report")).StatusCode);
    }

    [Fact]
    public void TheServiceWillNotStartWithoutAKey() =>
        Assert.Throws<InvalidOperationException>(() => ApiHost.Create(new ApiOptions { ApiKey = " ", DataDir = Path.GetTempPath() }));

    [Fact]
    public async Task ValidRequest_IsAccepted_Runs_AndProducesSummaryReportCsvAndJson()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());

        var accepted = await api.PostScanAsync(ApiFixture.Request("Shop"));
        var id = accepted.GetProperty("id").GetString()!;
        var done = await api.WaitForAsync(id, "completed");

        var summary = done.GetProperty("summary");
        Assert.Equal(2, summary.GetProperty("failedRules").GetInt32());
        Assert.Equal(3, summary.GetProperty("places").GetInt32());
        Assert.Equal(1, summary.GetProperty("rulesByImpact").GetProperty("critical").GetInt32());
        Assert.Equal(1, summary.GetProperty("rulesByImpact").GetProperty("serious").GetInt32());
        Assert.True(summary.GetProperty("hoursHigh").GetDouble() > summary.GetProperty("hoursLow").GetDouble());
        Assert.False(summary.GetProperty("manualReviewIncluded").GetBoolean());

        var report = await api.Client.GetAsync($"/api/scans/{id}/report");
        Assert.Equal(HttpStatusCode.OK, report.StatusCode);
        Assert.Equal("text/html", report.Content.Headers.ContentType!.MediaType);
        Assert.Contains("Accessibility scan report: Shop", await report.Content.ReadAsStringAsync());
        Assert.Contains("default-src 'none'", report.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", report.Headers.GetValues("X-Content-Type-Options").Single());

        var csv = await api.Client.GetAsync($"/api/scans/{id}/findings.csv");
        Assert.StartsWith("Work Item Type,Title,Repro Steps,Severity,Priority,Tags", await csv.Content.ReadAsStringAsync());
        Assert.Contains("attachment", csv.Content.Headers.ContentDisposition!.ToString());

        var scanJson = await api.Client.GetFromJsonAsync<JsonElement>($"/api/scans/{id}/scan.json");
        Assert.Equal(2, scanJson.GetProperty("findings").GetArrayLength());
    }

    [Fact]
    public async Task TheStatusNeverShowsTheSteps_AndTheRequestIsNeverWrittenToDisk()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        var body = new
        {
            name = "Login flow",
            pages = new[]
            {
                new
                {
                    name = "Login",
                    url = "https://93.184.216.34/login",
                    steps = new[] { new { action = "fill", selector = "#password", value = "hunter2-the-password" } },
                },
            },
        };

        var id = (await api.PostScanAsync(body)).GetProperty("id").GetString()!;
        var done = await api.WaitForAsync(id, "completed");

        Assert.DoesNotContain("hunter2", done.GetRawText());
        foreach (var file in Directory.GetFiles(api.DataDir, "*", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain("hunter2", await File.ReadAllTextAsync(file));
        }
    }

    [Theory]
    [InlineData("http://127.0.0.1/")]
    [InlineData("http://10.1.2.3/")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://localhost:8080/")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("ftp://93.184.216.34/")]
    [InlineData("http://user:pass@93.184.216.34/")]
    public async Task AddressesThatAreNotPublic_AreRefusedAndNothingRuns(string url)
    {
        var runner = new FakeRunner();
        await using var api = await ApiFixture.StartAsync(runner);

        var response = await api.Client.PostAsync("/api/scans", ApiFixture.Json(ApiFixture.Request(url: url)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString();
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Empty(runner.Calls);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{}")]
    [InlineData("""{ "pages": [] }""")]
    [InlineData("""{ "pages": [ { "name": "x", "url": "" } ] }""")]
    [InlineData("""{ "pages": [ { "name": "x", "url": "https://93.184.216.34/", "steps": [ { "action": "hover", "selector": "#a" } ] } ] }""")]
    [InlineData("""{ "pages": [ { "name": "x", "url": "https://93.184.216.34/" } ], "tags": ["'; alert(1); '"] }""")]
    [InlineData("""{ "pages": [ { "name": "x", "url": "https://93.184.216.34/" } ], "rateCard": { "hourlyRate": -5 } }""")]
    public async Task BadRequests_AreRefusedWithAClearError(string body)
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());

        var response = await api.Client.PostAsync("/api/scans", new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()));
    }

    [Fact]
    public async Task TooManyPages_AreRefused()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner(), options => options.MaxPages = 1);
        var body = new { pages = new[] { new { name = "a", url = "https://93.184.216.34/" }, new { name = "b", url = "https://93.184.216.34/b" } } };

        var response = await api.Client.PostAsync("/api/scans", ApiFixture.Json(body));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ABrowserChosenByTheClient_IsIgnored_TheOperatorChoiceIsUsed()
    {
        var runner = new FakeRunner();
        await using var api = await ApiFixture.StartAsync(runner, options => options.BrowserExecutablePath = "C:/operator/browser.exe");
        var body = new
        {
            pages = new[] { new { name = "Home", url = "https://93.184.216.34/" } },
            browser = new { executablePath = "C:/evil/run-me.exe", channel = "chrome", headless = false },
        };

        var id = (await api.PostScanAsync(body)).GetProperty("id").GetString()!;
        await api.WaitForAsync(id, "completed");

        var config = Assert.Single(runner.Calls);
        Assert.Equal("C:/operator/browser.exe", config.Browser.ExecutablePath);
        Assert.Equal("operator-choice", config.Browser.Channel);
        Assert.True(config.Browser.Headless);
    }

    [Fact]
    public async Task WhenTheQueueIsFull_TheNextScanGets429WithRetryAfter()
    {
        var release = new TaskCompletionSource();
        var runner = new FakeRunner(async _ =>
        {
            await release.Task;
            return FakeRunner.DefaultPages();
        });
        await using var api = await ApiFixture.StartAsync(runner, options => options.QueueCapacity = 1);

        var first = (await api.PostScanAsync()).GetProperty("id").GetString()!;
        await api.WaitForAsync(first, "running");           // the worker took it: the queue is empty again
        var second = (await api.PostScanAsync()).GetProperty("id").GetString()!;   // fills the queue (capacity 1)
        var third = await api.Client.PostAsync("/api/scans", ApiFixture.Json(ApiFixture.Request()));

        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.True(third.Headers.Contains("Retry-After"));

        release.SetResult();
        await api.WaitForAsync(first, "completed");
        await api.WaitForAsync(second, "completed");
    }

    [Fact]
    public async Task Downloads_BeforeTheScanFinishes_Get409_AndUnknownIdsGet404()
    {
        var release = new TaskCompletionSource();
        var runner = new FakeRunner(async _ =>
        {
            await release.Task;
            return FakeRunner.DefaultPages();
        });
        await using var api = await ApiFixture.StartAsync(runner);

        var id = (await api.PostScanAsync()).GetProperty("id").GetString()!;
        await api.WaitForAsync(id, "running");

        Assert.Equal(HttpStatusCode.Conflict, (await api.Client.GetAsync($"/api/scans/{id}/report")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await api.Client.GetAsync($"/api/scans/{id}/findings.csv")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await api.Client.PutAsync($"/api/scans/{id}/manual-review", ApiFixture.Json(new { name = "x", flows = Array.Empty<object>() }))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.Client.GetAsync("/api/scans/0123456789abcdef")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.Client.GetAsync("/api/scans/..%2f..%2fsecrets/report")).StatusCode);

        release.SetResult();
        await api.WaitForAsync(id, "completed");
    }

    [Fact]
    public async Task OldFinishedScans_AreForgottenAndDeletedBeyondTheLimit()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner(), options => options.MaxStoredScans = 2);

        var first = (await api.PostScanAsync()).GetProperty("id").GetString()!;
        await api.WaitForAsync(first, "completed");
        var second = (await api.PostScanAsync()).GetProperty("id").GetString()!;
        await api.WaitForAsync(second, "completed");
        var third = (await api.PostScanAsync()).GetProperty("id").GetString()!;
        await api.WaitForAsync(third, "completed");

        Assert.Equal(HttpStatusCode.NotFound, (await api.Client.GetAsync($"/api/scans/{first}")).StatusCode);
        Assert.False(Directory.Exists(Path.Combine(api.DataDir, first)));
        Assert.Equal(HttpStatusCode.OK, (await api.Client.GetAsync($"/api/scans/{second}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.Client.GetAsync($"/api/scans/{third}")).StatusCode);
    }

    [Fact]
    public async Task AFailingRunner_MarksTheScanFailed_WithoutLeakingTheDetails()
    {
        var runner = new FakeRunner(_ => throw new InvalidOperationException("boom at C:\\secret\\server\\path"));
        await using var api = await ApiFixture.StartAsync(runner);

        var id = (await api.PostScanAsync()).GetProperty("id").GetString()!;
        var failed = await api.WaitForAsync(id, "failed");

        var error = failed.GetProperty("error").GetString()!;
        Assert.DoesNotContain("boom", error);
        Assert.DoesNotContain("secret", error);
        Assert.Contains("failed", error);
    }

    [Fact]
    public async Task ManualReview_CanBeAddedAfterTheScan_AndChangesTheReportAndTheEstimate()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        var id = (await api.PostScanAsync()).GetProperty("id").GetString()!;
        var before = (await api.WaitForAsync(id, "completed")).GetProperty("summary");

        var manual = new
        {
            name = "Shop",
            flows = new[]
            {
                new
                {
                    flow = "Checkout", reviewer = "Example reviewer", screenReader = "NVDA", browser = "Edge", date = "2026-11-16",
                    checks = new[] { new { id = "keyboard", wcag = "2.1.1", question = "Keyboard only?", status = "fail", notes = "Trapped" } },
                    findings = new[] { new { title = "Date picker traps focus", wcag = "2.1.2", impact = "serious", steps = "Tab in", evidence = "none" } },
                },
            },
        };
        var put = await api.Client.PutAsync($"/api/scans/{id}/manual-review", ApiFixture.Json(manual));

        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var after = (await put.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("summary");
        Assert.True(after.GetProperty("manualReviewIncluded").GetBoolean());
        Assert.True(after.GetProperty("hoursLow").GetDouble() > before.GetProperty("hoursLow").GetDouble());
        var report = await api.Client.GetStringAsync($"/api/scans/{id}/report");
        Assert.Contains("Date picker traps focus", report);
    }

    [Fact]
    public async Task ManualReviewWithAnInvalidStatus_IsRefused()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        var id = (await api.PostScanAsync()).GetProperty("id").GetString()!;
        await api.WaitForAsync(id, "completed");
        var manual = new { name = "x", flows = new[] { new { flow = "F", checks = new[] { new { id = "keyboard", status = "maybe" } } } } };

        var put = await api.Client.PutAsync($"/api/scans/{id}/manual-review", ApiFixture.Json(manual));

        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        Assert.Contains("notTested, pass, fail or notApplicable", await put.Content.ReadAsStringAsync());
    }
}

public class ApiBrowserTests
{
    /// <summary>The whole service with a real browser: a page is served on this machine, the API scans it, and the findings come back.</summary>
    [BrowserFact]
    public async Task TheRealRunner_ScansAServedPage_AndReportsItsFailures()
    {
        var web = WebApplication.CreateBuilder().Build();
        var samplePath = Path.Combine(AppContext.BaseDirectory, "samples", "bad-page.html");
        web.MapGet("/bad", () => Results.File(samplePath, "text/html"));
        web.Urls.Add("http://127.0.0.1:0");
        await web.StartAsync();
        try
        {
            var pageUrl = web.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First() + "/bad";
            await using var api = await ApiFixture.StartAsync(
                new BrowserScanRunner(),
                options =>
                {
                    options.AllowPrivateNetworks = true;   // the page is served on this machine on purpose
                    options.BrowserChannel = "";
                    options.PageTimeoutMs = 20000;
                });

            var id = (await api.PostScanAsync(ApiFixture.Request("Served page", pageUrl))).GetProperty("id").GetString()!;
            var done = await api.WaitForAsync(id, "completed", seconds: 90);

            var summary = done.GetProperty("summary");
            Assert.Equal(1, summary.GetProperty("pagesScanned").GetInt32());
            Assert.True(summary.GetProperty("failedRules").GetInt32() >= 5);
            Assert.True(summary.GetProperty("rulesByImpact").GetProperty("critical").GetInt32() >= 2);
            Assert.Contains("image-alt", await api.Client.GetStringAsync($"/api/scans/{id}/report"));
        }
        finally
        {
            await web.StopAsync();
            await web.DisposeAsync();
        }
    }
}
