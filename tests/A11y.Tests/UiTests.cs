using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using A11y.Api;

namespace A11y.Tests;

/// <summary>The web interface as served by the API, checked over plain HTTP: what it serves, how a session works, and what it refuses.</summary>
public class WebInterfaceHttpTests
{
    private static HttpClient NewClient(ApiFixture api)
    {
        // Cookies are handled by hand in these tests, so every header can be checked.
        var client = new HttpClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = api.Client.BaseAddress };
        return client;
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, string? cookie = null, bool fromInterface = false, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        if (fromInterface)
        {
            request.Headers.Add("X-A11y-Client", "ui");
        }

        return request;
    }

    private static async Task<string> SignInAsync(HttpClient client)
    {
        var response = await client.SendAsync(Request(HttpMethod.Post, "/api/session", fromInterface: true, content: ApiFixture.Json(new { key = ApiFixture.Key })));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var setCookie = response.Headers.GetValues("Set-Cookie").Single();
        return setCookie.Split(';')[0];   // "a11y_session=<token>"
    }

    [Theory]
    [InlineData("/", "text/html")]
    [InlineData("/scan", "text/html")]
    [InlineData("/manual", "text/html")]
    [InlineData("/guide", "text/html")]
    [InlineData("/ui/guide.js", "text/javascript")]
    [InlineData("/ui/app.css", "text/css")]
    [InlineData("/ui/app.js", "text/javascript")]
    [InlineData("/ui/index.js", "text/javascript")]
    [InlineData("/ui/scan.js", "text/javascript")]
    [InlineData("/ui/manual.js", "text/javascript")]
    public async Task ThePagesAndTheirFiles_AreServedWithoutAKey_WithStrictSecurityHeaders(string path, string contentType)
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        using var client = NewClient(api);

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(contentType, response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("script-src 'self'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Theory]
    [InlineData("/ui/nope.js")]
    [InlineData("/ui/..%2fappsettings.json")]
    [InlineData("/ui/%2e%2e/a11y-api.dll")]
    public async Task AnythingThatIsNotAnInterfaceFile_IsNotFound(string path)
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        using var client = NewClient(api);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task TheInterfaceFiles_HaveNoInlineScriptNoInlineStyleNoEventAttributesAndNoRiskyCalls()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        using var client = NewClient(api);

        foreach (var name in UiAssets.Names)
        {
            var text = await client.GetStringAsync($"/ui/{name}");
            if (name.EndsWith(".html", StringComparison.Ordinal))
            {
                Assert.DoesNotMatch(@"<script(?![^>]*\bsrc=)", text);
                Assert.DoesNotMatch(@"\sstyle\s*=", text);
                Assert.DoesNotMatch(@"\son[a-z]+\s*=", text);
                Assert.DoesNotMatch(@"https?://", text.Replace("http://www.w3.org", ""));   // nothing loaded from another site
            }

            if (name.EndsWith(".js", StringComparison.Ordinal))
            {
                // Text from scanned sites must only ever enter the page as text.
                Assert.DoesNotContain("innerHTML", text);
                Assert.DoesNotContain("outerHTML", text);
                Assert.DoesNotContain("insertAdjacentHTML", text);
                Assert.DoesNotContain("document.write", text);
                Assert.DoesNotMatch(@"\beval\s*\(", text);
                Assert.DoesNotContain("localStorage", text);   // the key is never kept in the page
                Assert.DoesNotContain("sessionStorage", text);
            }
        }
    }

    [Fact]
    public async Task SigningIn_NeedsTheInterfaceHeader_AndAWrongKeyGets401WithNoCookie()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        using var client = NewClient(api);

        var withoutHeader = await client.SendAsync(Request(HttpMethod.Post, "/api/session", content: ApiFixture.Json(new { key = ApiFixture.Key })));
        var wrongKey = await client.SendAsync(Request(HttpMethod.Post, "/api/session", fromInterface: true, content: ApiFixture.Json(new { key = "nope" })));

        Assert.Equal(HttpStatusCode.Forbidden, withoutHeader.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongKey.StatusCode);
        Assert.False(wrongKey.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task TheSessionCookie_IsHttpOnlyAndSameSiteStrict_AndOpensTheApiWithoutTheKey()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        using var client = NewClient(api);

        var response = await client.SendAsync(Request(HttpMethod.Post, "/api/session", fromInterface: true, content: ApiFixture.Json(new { key = ApiFixture.Key })));
        var setCookie = response.Headers.GetValues("Set-Cookie").Single();
        var cookie = setCookie.Split(';')[0];

        Assert.StartsWith("a11y_session=", cookie);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ApiFixture.Key, setCookie);     // the cookie is a random token, never the key

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Request(HttpMethod.Get, "/api/scans"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Request(HttpMethod.Get, "/api/scans", cookie))).StatusCode);
        var state = await (await client.SendAsync(Request(HttpMethod.Get, "/api/session", cookie))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(state.GetProperty("signedIn").GetBoolean());
        var anonymous = await (await client.SendAsync(Request(HttpMethod.Get, "/api/session"))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(anonymous.GetProperty("signedIn").GetBoolean());
    }

    [Fact]
    public async Task AChangeMadeWithTheCookieAlone_IsRefused_ItNeedsTheInterfaceHeader()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        using var client = NewClient(api);
        var cookie = await SignInAsync(client);

        var forged = await client.SendAsync(Request(HttpMethod.Post, "/api/scans", cookie, content: ApiFixture.Json(ApiFixture.Request())));
        var real = await client.SendAsync(Request(HttpMethod.Post, "/api/scans", cookie, fromInterface: true, content: ApiFixture.Json(ApiFixture.Request())));

        Assert.Equal(HttpStatusCode.Forbidden, forged.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, real.StatusCode);
    }

    [Fact]
    public async Task TheApiKeyHeader_StillWorksWithoutTheInterfaceHeader()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());

        var response = await api.Client.PostAsync("/api/scans", ApiFixture.Json(ApiFixture.Request()));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    [Fact]
    public async Task SigningOut_EndsTheSession()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        using var client = NewClient(api);
        var cookie = await SignInAsync(client);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(Request(HttpMethod.Delete, "/api/session", cookie))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Request(HttpMethod.Delete, "/api/session", cookie, fromInterface: true))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Request(HttpMethod.Get, "/api/scans", cookie))).StatusCode);
    }

    [Fact]
    public async Task AfterTooManyWrongKeys_SigningInIsRefusedForAWhile_EvenWithTheRightKey()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        using var client = NewClient(api);

        for (var attempt = 0; attempt < 10; attempt++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await client.SendAsync(Request(HttpMethod.Post, "/api/session", fromInterface: true, content: ApiFixture.Json(new { key = $"guess-{attempt}" })))).StatusCode);
        }

        var locked = await client.SendAsync(Request(HttpMethod.Post, "/api/session", fromInterface: true, content: ApiFixture.Json(new { key = ApiFixture.Key })));

        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        Assert.True(locked.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task TheScanList_ShowsTheNewestFirst_AndTheManualTemplateHasOneFlowPerPage()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        var body = new { name = "First", pages = new object[] { new { url = "https://93.184.216.34/" }, new { name = "Cart", url = "https://93.184.216.34/cart" } } };
        var first = (await api.PostScanAsync(body)).GetProperty("id").GetString()!;
        await api.WaitForAsync(first, "completed");
        var second = (await api.PostScanAsync(ApiFixture.Request("Second"))).GetProperty("id").GetString()!;
        await api.WaitForAsync(second, "completed");

        var list = await api.Client.GetFromJsonAsync<JsonElement>("/api/scans");
        var template = await api.Client.GetFromJsonAsync<JsonElement>($"/api/scans/{first}/manual-review");

        Assert.Equal(new[] { "Second", "First" }, list.EnumerateArray().Select(scan => scan.GetProperty("name").GetString()));
        var flows = template.GetProperty("flows").EnumerateArray().ToList();
        Assert.Equal(new[] { "Page 1", "Cart" }, flows.Select(flow => flow.GetProperty("flow").GetString()));   // an unnamed page gets a name
        Assert.All(flows, flow => Assert.Equal(14, flow.GetProperty("checks").GetArrayLength()));
        Assert.All(flows.SelectMany(flow => flow.GetProperty("checks").EnumerateArray()), check => Assert.Equal("notTested", check.GetProperty("status").GetString()));
    }
}

/// <summary>The web interface in a real browser: it works with the keyboard and the mouse, and every state of every page passes the same engine the product uses.</summary>
public class WebInterfaceBrowserTests
{
    private static async Task AssertAccessibleAsync(UiBrowser ui, string state)
    {
        var problems = await ui.AxeProblemsAsync();
        Assert.True(problems.Length == 0, $"Accessibility problems in the state '{state}':\n{problems}");
    }

    private static string Submit(string form) => $"{form} button[type=submit]";

    /// <summary>Proof that the accessibility checks of these tests can fail: the helper must report the problems of a page that has them.</summary>
    [BrowserFact]
    public async Task TheAxeHelper_ReallyFindsProblemsInAPageThatHasThem()
    {
        await using var ui = await UiBrowser.StartAsync();
        await ui.GoToAsync(new Uri(Path.Combine(AppContext.BaseDirectory, "samples", "bad-page.html")).AbsoluteUri);

        var problems = await ui.AxeProblemsAsync();

        Assert.Contains("image-alt", problems);
        Assert.Contains("color-contrast", problems);
        Assert.Contains("label", problems);
    }

    [BrowserFact]
    public async Task SignIn_AndTheNewScanForm_WorkAndPassAxeInEveryState()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        var origin = api.Client.BaseAddress!.ToString().TrimEnd('/');
        await using var ui = await UiBrowser.StartAsync();

        await ui.GoToAsync(origin + "/");
        await ui.WaitUntilAsync("!document.getElementById('signin').hidden");
        Assert.Equal("true", await ui.EvalAsync("document.body.querySelector('a[href]').classList.contains('skip')"));   // the skip link comes first
        Assert.Equal("Accessibility scans - a11y-poc", await ui.EvalAsync("document.title"));
        await AssertAccessibleAsync(ui, "signed out");

        // Submitting with nothing typed: the error is announced and the focus goes to the field.
        await ui.ClickAsync(Submit("#signin-form"));
        await ui.WaitUntilAsync("!document.getElementById('signin-error').hidden");
        Assert.Contains("Enter the API key", await ui.TextAsync("#signin-error"));
        Assert.Equal("key", await ui.ActiveIdAsync());
        await AssertAccessibleAsync(ui, "sign in error");

        await ui.FillAsync("#key", "the-wrong-key");
        await ui.ClickAsync(Submit("#signin-form"));
        await ui.WaitUntilAsync("document.getElementById('signin-error').textContent.includes('not accepted')");
        Assert.Equal("key", await ui.ActiveIdAsync());

        await ui.FillAsync("#key", ApiFixture.Key);
        await ui.ClickAsync(Submit("#signin-form"));
        await ui.WaitUntilAsync("!document.getElementById('app').hidden && document.getElementById('signin').hidden");
        Assert.Equal("new-title", await ui.ActiveIdAsync());
        Assert.Equal("", await ui.EvalAsync("localStorage.length + sessionStorage.length === 0 ? '' : 'the key was stored'"));
        await AssertAccessibleAsync(ui, "signed in, first page row");

        // Pages can be added and removed, and the names people hear follow the position.
        await ui.ClickAsync("#add-page");
        await ui.WaitUntilAsync("document.querySelectorAll('.page-row').length === 2");
        Assert.Equal("page-name-2", await ui.ActiveIdAsync());
        Assert.Equal("Page 2", await ui.TextAsync(".page-row:nth-of-type(2) legend"));
        Assert.Equal("Remove page 2", await ui.TextAsync(".page-row:nth-of-type(2) button.remove"));
        await AssertAccessibleAsync(ui, "two page rows");

        // Starting with empty addresses shows an error summary that takes the focus; its links go to the fields.
        await ui.ClickAsync("#start");
        await ui.WaitUntilAsync("!document.getElementById('form-errors').hidden");
        Assert.Equal("form-errors", await ui.ActiveIdAsync());
        Assert.Contains("Enter the address of page 1", await ui.TextAsync("#form-errors"));
        Assert.Contains("Enter the address of page 2", await ui.TextAsync("#form-errors"));
        await AssertAccessibleAsync(ui, "error summary");
        await ui.ClickAsync("#form-errors a");
        Assert.Equal("page-url-1", await ui.ActiveIdAsync());

        // Bad steps are reported too.
        await ui.FillAsync("#page-url-1", "https://93.184.216.34/");
        await ui.FillAsync("#page-url-2", "https://93.184.216.34/cart");
        await ui.FillAsync("#page-steps-2", "{ not a list");
        await ui.ClickAsync("#start");
        await ui.WaitUntilAsync("document.getElementById('form-errors').textContent.includes('JSON list')");

        // Removing a page puts the focus on the button that adds one.
        await ui.ClickAsync(".page-row:nth-of-type(2) button.remove");
        await ui.WaitUntilAsync("document.querySelectorAll('.page-row').length === 1");
        Assert.Equal("add-page", await ui.ActiveIdAsync());
        Assert.Equal("true", await ui.EvalAsync("document.querySelector('.page-row button.remove').hidden"));   // one page left: nothing to remove
    }

    [BrowserFact]
    public async Task TheOptionsToFindMorePages_AreHiddenUntilChosen_AreChecked_PassAxe_AndReachTheScan()
    {
        var runner = new FakeRunner();
        await using var api = await ApiFixture.StartAsync(runner);
        var origin = api.Client.BaseAddress!.ToString().TrimEnd('/');
        await using var ui = await UiBrowser.StartAsync();

        await ui.GoToAsync(origin + "/");
        await ui.WaitUntilAsync("!document.getElementById('signin').hidden");
        await ui.FillAsync("#key", ApiFixture.Key);
        await ui.ClickAsync(Submit("#signin-form"));
        await ui.WaitUntilAsync("!document.getElementById('app').hidden");

        // Hidden until the box is ticked, and the box says which region it controls.
        Assert.Equal("true", await ui.EvalAsync("document.getElementById('crawl-options').hidden"));
        Assert.Equal("crawl-options", await ui.EvalAsync("document.getElementById('crawl').getAttribute('aria-controls')"));
        await ui.ClickAsync("#crawl");
        await ui.WaitUntilAsync("!document.getElementById('crawl-options').hidden");
        await AssertAccessibleAsync(ui, "options to find more pages shown");

        // A page limit out of range and a path without a slash are reported together, with links to the fields.
        await ui.FillAsync("#page-url-1", "https://93.184.216.34/");
        await ui.FillAsync("#crawl-max-pages", "99");
        await ui.FillAsync("#crawl-exclude", "admin");
        await ui.ClickAsync("#start");
        await ui.WaitUntilAsync("!document.getElementById('form-errors').hidden");
        Assert.Equal("form-errors", await ui.ActiveIdAsync());
        Assert.Contains("to 30", await ui.TextAsync("#form-errors"));
        Assert.Contains("start with a slash", await ui.TextAsync("#form-errors"));
        await AssertAccessibleAsync(ui, "errors in the options to find more pages");
        await ui.ClickAsync("#form-errors a");
        Assert.Equal("crawl-max-pages", await ui.ActiveIdAsync());
        Assert.Empty(runner.Calls);

        // Fixed, the choices travel with the request.
        await ui.FillAsync("#crawl-max-pages", "7");
        await ui.FillAsync("#crawl-depth", "3");
        await ui.ClickAsync("#crawl-folder");
        await ui.FillAsync("#crawl-exclude", "/admin\n  /cart  \n");
        await ui.ClickAsync("#start");
        await ui.WaitUntilAsync("location.pathname === '/scan' && !document.getElementById('results').hidden");

        var crawl = Assert.Single(runner.Calls).Crawl;
        Assert.NotNull(crawl);
        Assert.Equal(7, crawl!.MaxPages);
        Assert.Equal(3, crawl.MaxDepth);
        Assert.True(crawl.StayInFolder);
        Assert.Equal(new[] { "/admin", "/cart" }, crawl.ExcludePaths);
    }

    [BrowserFact]
    public async Task WithTheBoxNotTicked_TheRequestHasNoCrawl()
    {
        var runner = new FakeRunner();
        await using var api = await ApiFixture.StartAsync(runner);
        var origin = api.Client.BaseAddress!.ToString().TrimEnd('/');
        await using var ui = await UiBrowser.StartAsync();

        await ui.GoToAsync(origin + "/");
        await ui.WaitUntilAsync("!document.getElementById('signin').hidden");
        await ui.FillAsync("#key", ApiFixture.Key);
        await ui.ClickAsync(Submit("#signin-form"));
        await ui.WaitUntilAsync("!document.getElementById('app').hidden");

        await ui.FillAsync("#page-url-1", "https://93.184.216.34/");
        await ui.FillAsync("#crawl-max-pages", "99");   // ignored: the box is not ticked
        await ui.ClickAsync("#start");
        await ui.WaitUntilAsync("location.pathname === '/scan' && !document.getElementById('results').hidden");

        Assert.Null(Assert.Single(runner.Calls).Crawl);
    }

    [BrowserFact]
    public async Task AScan_IsStartedFromTheForm_ShowsItsResults_AndPassesAxe()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        var origin = api.Client.BaseAddress!.ToString().TrimEnd('/');
        await using var ui = await UiBrowser.StartAsync();

        await ui.GoToAsync(origin + "/");
        await ui.WaitUntilAsync("!document.getElementById('signin').hidden");
        await ui.FillAsync("#key", ApiFixture.Key);
        await ui.ClickAsync(Submit("#signin-form"));
        await ui.WaitUntilAsync("!document.getElementById('app').hidden");

        await ui.FillAsync("#scan-name", "UI demo");
        await ui.FillAsync("#page-name-1", "Home");
        await ui.FillAsync("#page-url-1", "https://93.184.216.34/");
        await ui.ClickAsync("#start");

        await ui.WaitUntilAsync("location.pathname === '/scan' && !document.getElementById('results').hidden");
        Assert.Equal("Scan: UI demo", await ui.TextAsync("#scan-title"));
        Assert.Equal("Scan: UI demo - a11y-poc", await ui.EvalAsync("document.title"));
        Assert.Contains("2, in 3 places", await ui.TextAsync("#summary"));
        Assert.Contains("hours", await ui.TextAsync("#estimate"));
        await ui.WaitUntilAsync("document.querySelectorAll('#findings table tbody tr').length === 2");
        Assert.Contains("image-alt", await ui.TextAsync("#findings"));
        Assert.EndsWith("/report", await ui.EvalAsync("document.getElementById('link-report').getAttribute('href')"));
        Assert.EndsWith("/findings.csv", await ui.EvalAsync("document.getElementById('link-csv').getAttribute('href')"));
        await AssertAccessibleAsync(ui, "scan results");

        // The report that the link opens is itself accessible, and it opens with the session cookie alone.
        var report = await ui.EvalAsync("fetch(document.getElementById('link-report').href, { credentials: 'same-origin' }).then(r => r.status + ' ' + r.headers.get('Content-Type'))");
        Assert.StartsWith("200 text/html", report);

        // Back to the list: the scan is there, with a link to it.
        await ui.GoToAsync(origin + "/");
        await ui.WaitUntilAsync("!document.getElementById('app').hidden && document.querySelectorAll('#recent tbody tr').length === 1");
        Assert.Contains("UI demo", await ui.TextAsync("#recent"));
        await AssertAccessibleAsync(ui, "list with one scan");
    }

    [BrowserFact]
    public async Task TheManualReview_CanBeFilledInSaved_AndPassesAxeInEveryState()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        var origin = api.Client.BaseAddress!.ToString().TrimEnd('/');
        await using var ui = await UiBrowser.StartAsync();

        await ui.GoToAsync(origin + "/");
        await ui.WaitUntilAsync("!document.getElementById('signin').hidden");
        await ui.FillAsync("#key", ApiFixture.Key);
        await ui.ClickAsync(Submit("#signin-form"));
        await ui.WaitUntilAsync("!document.getElementById('app').hidden");
        await ui.FillAsync("#page-url-1", "https://93.184.216.34/");
        await ui.ClickAsync("#start");
        await ui.WaitUntilAsync("location.pathname === '/scan' && !document.getElementById('results').hidden");
        var id = await ui.ScanIdAsync();
        var before = (await api.GetScanAsync(id)).GetProperty("summary").GetProperty("hoursLow").GetDouble();

        await ui.ClickAsync("#link-manual");
        await ui.WaitUntilAsync("location.pathname === '/manual' && !document.getElementById('manual').hidden");
        Assert.Equal("14", await ui.EvalAsync("String(document.querySelectorAll('#flows tbody tr').length)"));
        await AssertAccessibleAsync(ui, "manual review, empty");

        await ui.FillAsync("#flows tbody tr:first-child select", "fail");
        await ui.FillAsync("#flows tbody tr:first-child textarea", "Trapped in the date picker");
        await ui.EvalAsync("Array.from(document.querySelectorAll('button')).find(b => b.textContent.startsWith('Add a finding')).click()");
        Assert.Equal("title", await ui.EvalAsync("document.activeElement.getAttribute('data-role')"));
        await AssertAccessibleAsync(ui, "manual review, with an empty finding");

        // A finding without a title is reported, with the focus on the error summary.
        await ui.ClickAsync("#save");
        await ui.WaitUntilAsync("!document.getElementById('form-errors').hidden");
        Assert.Equal("form-errors", await ui.ActiveIdAsync());
        Assert.Contains("Enter a title for finding 1 of page 1", await ui.TextAsync("#form-errors"));

        await ui.FillAsync("fieldset.finding-entry input[data-role=title]", "Date picker traps keyboard focus");
        await ui.FillAsync("#flows fieldset.finding-entry select", "serious");
        await AssertAccessibleAsync(ui, "manual review, filled in");
        await ui.ClickAsync("#save");
        await ui.WaitUntilAsync("!document.getElementById('saved').hidden");
        await ui.WaitUntilAsync("document.getElementById('status').textContent.includes('Saved')");
        await AssertAccessibleAsync(ui, "manual review, saved");

        var after = await api.GetScanAsync(id);
        Assert.True(after.GetProperty("summary").GetProperty("manualReviewIncluded").GetBoolean());
        Assert.True(after.GetProperty("summary").GetProperty("hoursLow").GetDouble() > before);
        Assert.Contains("Date picker traps keyboard focus", await api.Client.GetStringAsync($"/api/scans/{id}/report"));

        // Opening the form again shows what was saved.
        await ui.GoToAsync($"{origin}/manual?id={id}");
        await ui.WaitUntilAsync("!document.getElementById('manual').hidden");
        Assert.Equal("fail", await ui.EvalAsync("document.querySelector('#flows tbody tr:first-child select').value"));
        Assert.Equal("Date picker traps keyboard focus", await ui.EvalAsync("document.querySelector('fieldset.finding-entry input[data-role=title]').value"));
    }

    [BrowserFact]
    public async Task APageOpenedWithoutASession_SendsYouToSignIn_AndABadScanIdSaysSo()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        var origin = api.Client.BaseAddress!.ToString().TrimEnd('/');
        await using var ui = await UiBrowser.StartAsync();

        await ui.GoToAsync($"{origin}/scan?id=0123456789abcdef0123456789abcdef");
        await ui.WaitUntilAsync("location.pathname === '/' && !document.getElementById('signin').hidden");

        await ui.GoToAsync($"{origin}/scan?id=not-an-id");
        await ui.WaitUntilAsync("!document.getElementById('scan-error').hidden");
        Assert.Contains("does not name a scan", await ui.TextAsync("#scan-error"));
        await AssertAccessibleAsync(ui, "bad scan id");
    }
}
