using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using A11y.Api;
using A11y.Core.Models;
using A11y.Scanner;
using A11y.Scanner.Cdp;

namespace A11y.Tests;

/// <summary>Helpers shared by the tests of saved sessions.</summary>
internal static class SessionTestFolders
{
    public static string NewFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "a11y-session-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>A folder of profiles, each with the profile.json that scripts/sign-in.ps1 writes.</summary>
    public static string Profiles(params (string Name, string Json)[] profiles)
    {
        var root = NewFolder();
        foreach (var (name, json) in profiles)
        {
            var folder = Path.Combine(root, name);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "profile.json"), json);
        }

        return root;
    }

    public static string Json(string note, params string[] hosts) =>
        JsonSerializer.Serialize(new { name = "x", allowedHosts = hosts, note, lastSignInAt = "2026-11-19T10:00:00Z" });

    public static void Delete(string folder)
    {
        // The browser can still be closing its helper processes for a moment.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }

                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(300);
            }
        }
    }
}

public class SessionProfilesTests
{
    [Fact]
    public void Names_are_short_lowercase_words_and_never_a_path()
    {
        Assert.True(SessionProfiles.IsValidName("timelu-dev"));
        Assert.True(SessionProfiles.IsValidName("a1"));
        foreach (var bad in new[] { null, "", "-x", "Timelu", "a b", "../x", "x/y", "x\\y", "a.b", new string('a', 41) })
        {
            Assert.False(SessionProfiles.IsValidName(bad), bad);
        }
    }

    [Fact]
    public void A_profile_is_found_by_name_with_its_hosts_in_lowercase()
    {
        var root = SessionTestFolders.Profiles(("dev", SessionTestFolders.Json("my note", "Dev.Example.COM", "api.example.com")));
        try
        {
            var profile = new SessionProfiles(root).Find("dev");

            Assert.NotNull(profile);
            Assert.Equal(new[] { "dev.example.com", "api.example.com" }, profile!.AllowedHosts);
            Assert.Equal("my note", profile.Note);
            Assert.Equal(Path.Combine(root, "dev", "browser"), profile.BrowserFolder);
        }
        finally
        {
            SessionTestFolders.Delete(root);
        }
    }

    [Fact]
    public void Blocked_hosts_are_dropped_from_a_profile_and_a_profile_left_with_none_is_not_usable()
    {
        var root = SessionTestFolders.Profiles(
            ("both", SessionTestFolders.Json("", "prod.example.com", "dev.example.com")),
            ("only-prod", SessionTestFolders.Json("", "PROD.example.com")));
        try
        {
            var profiles = new SessionProfiles(root, new[] { "prod.example.com" });

            Assert.Equal(new[] { "dev.example.com" }, profiles.Find("both")!.AllowedHosts);
            Assert.Null(profiles.Find("only-prod"));
            Assert.Equal(new[] { "both" }, profiles.List().Select(p => p.Name).ToArray());
            Assert.True(profiles.IsBlocked("Prod.Example.com"));
        }
        finally
        {
            SessionTestFolders.Delete(root);
        }
    }

    [Fact]
    public void A_folder_without_a_valid_profile_file_is_ignored()
    {
        var root = SessionTestFolders.Profiles(("broken", "{ not json"), ("empty", "{}"), ("good", SessionTestFolders.Json("", "dev.example.com")));
        Directory.CreateDirectory(Path.Combine(root, "no-file"));
        try
        {
            Assert.Equal(new[] { "good" }, new SessionProfiles(root).List().Select(p => p.Name).ToArray());
        }
        finally
        {
            SessionTestFolders.Delete(root);
        }
    }

    [Fact]
    public void With_no_folder_the_feature_is_off()
    {
        var profiles = new SessionProfiles(null);

        Assert.False(profiles.Enabled);
        Assert.Empty(profiles.List());
        Assert.Null(profiles.Find("dev"));
    }
}

public class SavedSessionApiTests
{
    private const string Host = "93.184.216.34";

    private static object Request(string profile, string url = $"https://{Host}/app", object[]? steps = null, object? crawl = null) => new
    {
        name = "Signed in",
        profile,
        crawl,
        pages = new[] { new { name = "Home", url, steps = steps ?? Array.Empty<object>() } },
    };

    private static async Task<string> RefusalAsync(ApiFixture api, object request)
    {
        var response = await api.Client.PostAsync("/api/scans", ApiFixture.Json(request));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;
    }

    private static async Task WithProfiles(Func<ApiFixture, FakeRunner, string, Task> test, Action<ApiOptions>? configure = null)
    {
        var root = SessionTestFolders.Profiles(("timelu-dev", SessionTestFolders.Json("Dev account", Host, "other.example.test")));
        try
        {
            var runner = new FakeRunner();
            await using var api = await ApiFixture.StartAsync(runner, options =>
            {
                options.ProfilesDir = root;
                options.BlockedHosts.Add("blocked.example.test");
                configure?.Invoke(options);
            });
            await test(api, runner, root);
        }
        finally
        {
            SessionTestFolders.Delete(root);
        }
    }

    [Fact]
    public Task The_profiles_are_listed_with_their_name_and_hosts_and_nothing_about_the_folder() => WithProfiles(async (api, _, root) =>
    {
        var text = await api.Client.GetStringAsync("/api/profiles");

        var list = JsonSerializer.Deserialize<JsonElement>(text);
        var profile = Assert.Single(list.EnumerateArray());
        Assert.Equal("timelu-dev", profile.GetProperty("name").GetString());
        Assert.Equal(new[] { Host, "other.example.test" }, profile.GetProperty("hosts").EnumerateArray().Select(h => h.GetString()).ToArray());
        Assert.Equal("Dev account", profile.GetProperty("note").GetString());
        Assert.DoesNotContain(root, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("browser", text, StringComparison.OrdinalIgnoreCase);
    });

    [Fact]
    public async Task The_profile_list_needs_the_key()
    {
        await using var api = await ApiFixture.StartAsync();
        using var anonymous = new HttpClient { BaseAddress = api.Client.BaseAddress };

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/profiles")).StatusCode);
    }

    [Fact]
    public async Task With_the_feature_off_the_list_is_empty_and_a_scan_with_a_profile_is_refused()
    {
        await using var api = await ApiFixture.StartAsync();

        Assert.Equal("[]", (await api.Client.GetStringAsync("/api/profiles")).Trim());
        Assert.Contains("not enabled", await RefusalAsync(api, Request("timelu-dev")));
    }

    [Fact]
    public Task An_unknown_profile_and_a_name_that_is_a_path_are_refused() => WithProfiles(async (api, _, _) =>
    {
        Assert.Contains("no saved session", await RefusalAsync(api, Request("nope")));
        Assert.Contains("no saved session", await RefusalAsync(api, Request("../timelu-dev")));
    });

    [Fact]
    public Task A_scan_with_a_profile_runs_in_the_profile_and_redacts_and_goes_slowly() => WithProfiles(async (api, runner, root) =>
    {
        var scan = await api.PostScanAsync(Request("timelu-dev"));
        var done = await api.WaitForAsync(scan.GetProperty("id").GetString()!, "completed");

        var config = Assert.Single(runner.Calls);
        Assert.Equal(Path.Combine(root, "timelu-dev", "browser"), config.Browser.ProfileDir);
        Assert.Equal(new[] { Host, "other.example.test" }, config.Browser.AllowedFinalHosts);
        Assert.True(config.Browser.Redact);
        Assert.True(config.DelayMs >= 1234);
        Assert.Null(config.Crawl);
        Assert.True(done.GetProperty("savedSession").GetBoolean());
        Assert.DoesNotContain(root, done.ToString(), StringComparison.OrdinalIgnoreCase);
    }, options => options.ProfileDelayMs = 1234);

    [Fact]
    public async Task A_scan_without_a_profile_is_as_before()
    {
        var runner = new FakeRunner();
        await using var api = await ApiFixture.StartAsync(runner);

        var scan = await api.PostScanAsync();
        var done = await api.WaitForAsync(scan.GetProperty("id").GetString()!, "completed");

        var config = Assert.Single(runner.Calls);
        Assert.Null(config.Browser.ProfileDir);
        Assert.Empty(config.Browser.AllowedFinalHosts);
        Assert.False(config.Browser.Redact);
        Assert.False(done.GetProperty("savedSession").GetBoolean());
    }

    [Fact]
    public Task A_scan_with_a_profile_only_scans_the_listed_pages() => WithProfiles(async (api, _, _) =>
    {
        Assert.Contains("does not follow links", await RefusalAsync(api, Request("timelu-dev", crawl: new { maxPages = 5 })));
    });

    [Fact]
    public Task A_scan_with_a_profile_allows_only_waitFor_steps() => WithProfiles(async (api, _, _) =>
    {
        foreach (var action in new[] { "click", "fill", "press" })
        {
            var steps = new object[] { new { action, selector = "#go", value = "x" } };
            Assert.Contains("only allows waitFor", await RefusalAsync(api, Request("timelu-dev", steps: steps)));
        }

        var accepted = await api.PostScanAsync(Request("timelu-dev", steps: new object[] { new { action = "waitFor", selector = "nav" } }));
        await api.WaitForAsync(accepted.GetProperty("id").GetString()!, "completed");
    });

    [Fact]
    public Task A_scan_with_a_profile_cannot_read_the_environment() => WithProfiles(async (api, _, _) =>
    {
        Assert.Contains("cannot use", await RefusalAsync(api, Request("timelu-dev", url: $"https://{Host}/${{A11Y_STEP_TOKEN}}")));
        var steps = new object[] { new { action = "waitFor", selector = "#${A11Y_STEP_TOKEN}" } };
        Assert.Contains("cannot use", await RefusalAsync(api, Request("timelu-dev", steps: steps)));
    });

    [Fact]
    public Task A_scan_with_a_profile_is_refused_on_any_other_host() => WithProfiles(async (api, _, _) =>
    {
        var other = await RefusalAsync(api, Request("timelu-dev", url: "https://93.184.216.35/app"));
        Assert.Contains("not on a host of this saved session", other);
        Assert.Contains(Host, other);

        // A host that only looks like an allowed one, because of a user name or a sub-domain, is another host.
        Assert.Contains("without a user name", await RefusalAsync(api, Request("timelu-dev", url: $"https://{Host}@93.184.216.35/")));
        Assert.Contains("not on a host", await RefusalAsync(api, Request("timelu-dev", url: $"https://www.{Host}.example.test/")));
    });

    [Fact]
    public Task A_blocked_host_is_refused_even_when_it_is_in_the_profile_file() => WithProfiles(async (api, _, root) =>
    {
        File.WriteAllText(
            Path.Combine(root, "timelu-dev", "profile.json"),
            SessionTestFolders.Json("", Host, "blocked.example.test"));

        var profile = Assert.Single(JsonSerializer.Deserialize<JsonElement>(await api.Client.GetStringAsync("/api/profiles")).EnumerateArray());
        Assert.Equal(new[] { Host }, profile.GetProperty("hosts").EnumerateArray().Select(h => h.GetString()).ToArray());
        Assert.Contains("not on a host", await RefusalAsync(api, Request("timelu-dev", url: "https://blocked.example.test/")));
    });

    [Fact]
    public Task A_scan_with_a_profile_needs_https_and_a_small_number_of_pages() => WithProfiles(async (api, _, _) =>
    {
        Assert.Contains("needs an https address", await RefusalAsync(api, Request("timelu-dev", url: $"http://{Host}/app")));

        var pages = Enumerable.Range(1, 3).Select(n => new { name = $"P{n}", url = $"https://{Host}/{n}" }).ToArray();
        Assert.Contains("at most 2 pages", await RefusalAsync(api, new { profile = "timelu-dev", pages }));
    }, options => options.MaxProfilePages = 2);

    [Fact]
    public async Task A_message_made_for_the_client_reaches_the_client_and_any_other_error_does_not()
    {
        var calls = 0;
        var runner = new FakeRunner(_ =>
        {
            if (++calls == 1)
            {
                throw new UserFacingException("The saved session is open in another browser window right now. Close that window and try again.");
            }

            throw new InvalidOperationException(@"Secret detail at C:\private\path");
        });
        await using var api = await ApiFixture.StartAsync(runner);

        var first = await api.WaitForAsync((await api.PostScanAsync()).GetProperty("id").GetString()!, "failed");
        var second = await api.WaitForAsync((await api.PostScanAsync()).GetProperty("id").GetString()!, "failed");

        Assert.Contains("open in another browser window", first.GetProperty("error").GetString());
        Assert.DoesNotContain("private", second.GetProperty("error").GetString());
        Assert.Contains("service log", second.GetProperty("error").GetString());
    }
}

/// <summary>
/// A real browser against a small site that behaves like an application with a sign-in on another host: the page of the account sends a visitor
/// without the cookie to localhost, and the same address answers for 127.0.0.1.
/// </summary>
public class SavedSessionBrowserTests
{
    private const string PrivatePage =
        "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Account</title></head><body><main>"
        + "<h1>Account of Maria Lopez</h1>"
        + "<img src=\"data:image/gif;base64,R0lGODlhAQABAAAAACH5BAEKAAEALAAAAAABAAEAAAICTAEAOw==\" data-owner=\"Maria\">"
        + "<a href=\"/invoices/maria-lopez-4200\"></a>"
        + "<p style=\"color:#ccc;background:#fff\">Salary 4,200 of Maria</p>"
        + "</main></body></html>";

    private static string[] Secrets => new[] { "Maria", "maria", "Lopez", "Salary", "4,200", "4200" };

    private static TestSite StartSite()
    {
        var site = TestSite.Start(alsoLocalhost: true);
        site.Html("/login", "Sign in");
        site.Handler = request =>
        {
            var path = request.Url!.AbsolutePath;
            if (path == "/start")
            {
                return new TestSite.Reply(200, "text/html; charset=utf-8", TestSite.Page("Start"), SetCookie: "sid=ok; Max-Age=86400; Path=/");
            }

            if (path == "/private")
            {
                return request.Cookies["sid"]?.Value == "ok"
                    ? new TestSite.Reply(200, "text/html; charset=utf-8", PrivatePage)
                    : new TestSite.Reply(302, "text/plain", "", Location: $"http://localhost:{site.Port}/login");
            }

            return null;
        };
        return site;
    }

    private static ScanConfig SessionConfig(string profile, string url, bool redact, params string[] allowedHosts)
    {
        var config = new ScanConfig { DelayMs = 0 };
        config.Browser.Channel = "";
        config.Browser.SettleMs = 200;
        config.Browser.TimeoutMs = 15000;
        config.Browser.LandingSeconds = 3;
        config.Browser.ProfileDir = profile;
        config.Browser.AllowedFinalHosts = allowedHosts.ToList();
        config.Browser.Redact = redact;
        config.Pages.Add(new PageSpec { Name = "Page", Url = url });
        return config;
    }

    private static string Everything(PageScan page) => string.Join(
        "\n",
        page.Violations.Concat(page.Incomplete).SelectMany(rule => rule.Nodes).SelectMany(node => new[] { node.Selector, node.Html, node.FailureSummary }));

    [BrowserFact]
    public async Task A_session_that_is_not_signed_in_is_reported_and_its_page_is_not_scanned()
    {
        await using var site = StartSite();
        var profile = SessionTestFolders.NewFolder();
        try
        {
            var pages = await BrowserScanner.ScanAsync(SessionConfig(profile, site.Origin + "/private", true, "127.0.0.1"));

            var page = Assert.Single(pages);
            Assert.NotNull(page.Error);
            Assert.Contains("not signed in", page.Error);
            Assert.Contains("localhost", page.Error);
            Assert.Empty(page.Violations);
            Assert.Empty(page.Incomplete);
        }
        finally
        {
            SessionTestFolders.Delete(profile);
        }
    }

    [BrowserFact]
    public async Task A_sign_in_is_kept_between_scans_and_the_text_of_the_page_is_left_out_of_what_is_kept()
    {
        await using var site = StartSite();
        var profile = SessionTestFolders.NewFolder();
        try
        {
            // The visit that sets a cookie that lasts stands for the sign-in done by hand.
            var signIn = await BrowserScanner.ScanAsync(SessionConfig(profile, site.Origin + "/start", false));
            Assert.Null(Assert.Single(signIn).Error);

            var redacted = Assert.Single(await BrowserScanner.ScanAsync(SessionConfig(profile, site.Origin + "/private", true, "127.0.0.1")));

            Assert.Null(redacted.Error);
            var rules = redacted.Violations.Select(rule => rule.RuleId).ToHashSet();
            foreach (var expected in new[] { "image-alt", "link-name", "color-contrast" })
            {
                Assert.Contains(expected, rules);
            }

            var kept = Everything(redacted);
            foreach (var secret in Secrets)
            {
                Assert.DoesNotContain(secret, kept);
            }

            Assert.Contains("<img", kept);
            Assert.Contains("\u2026", kept);
            Assert.True(Directory.Exists(profile));

            // The same session, asked not to redact, shows that the private text really was on the page.
            var plain = Assert.Single(await BrowserScanner.ScanAsync(SessionConfig(profile, site.Origin + "/private", false, "127.0.0.1")));
            Assert.Null(plain.Error);
            Assert.Contains("Salary 4,200 of Maria", Everything(plain));
        }
        finally
        {
            SessionTestFolders.Delete(profile);
        }
    }

    [BrowserFact]
    public async Task A_port_left_by_a_browser_that_was_killed_does_not_confuse_the_next_start()
    {
        await using var site = StartSite();
        var profile = SessionTestFolders.NewFolder();
        try
        {
            File.WriteAllText(Path.Combine(profile, "DevToolsActivePort"), "1\n/devtools/browser/stale");

            var pages = await BrowserScanner.ScanAsync(SessionConfig(profile, site.Origin + "/start", false));

            Assert.Null(Assert.Single(pages).Error);
        }
        finally
        {
            SessionTestFolders.Delete(profile);
        }
    }

    [BrowserFact]
    public async Task The_error_of_a_page_of_a_saved_session_does_not_quote_the_selector()
    {
        await using var site = StartSite();
        var profile = SessionTestFolders.NewFolder();
        try
        {
            var config = SessionConfig(profile, site.Origin + "/start", true, "127.0.0.1");
            config.Browser.TimeoutMs = 1500;
            config.Pages[0].Steps.Add(new StepSpec { Action = "waitFor", Selector = "#maria-secret" });

            var page = Assert.Single(await BrowserScanner.ScanAsync(config));

            Assert.Contains("did not appear", page.Error);
            Assert.DoesNotContain("maria-secret", page.Error);
        }
        finally
        {
            SessionTestFolders.Delete(profile);
        }
    }

    [WindowsOnlyFact]
    public void A_profile_held_open_by_another_browser_is_seen_as_in_use()
    {
        var profile = SessionTestFolders.NewFolder();
        try
        {
            Assert.False(BrowserProcess.ProfileInUse(profile));

            // Chrome and Edge hold this file for writing and let others only read it.
            using (new FileStream(Path.Combine(profile, "lockfile"), FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                Assert.True(BrowserProcess.ProfileInUse(profile));
            }

            Assert.False(BrowserProcess.ProfileInUse(profile));
        }
        finally
        {
            SessionTestFolders.Delete(profile);
        }
    }

    [BrowserFact]
    public async Task A_scan_with_a_profile_that_is_open_elsewhere_says_so_in_words_for_the_client()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var profile = SessionTestFolders.NewFolder();
        try
        {
            using var held = new FileStream(Path.Combine(profile, "lockfile"), FileMode.Create, FileAccess.Write, FileShare.Read);

            var error = await Assert.ThrowsAsync<UserFacingException>(
                () => BrowserScanner.ScanAsync(SessionConfig(profile, "http://127.0.0.1:9/", true, "127.0.0.1")));

            Assert.Contains("open in another browser window", error.Message);
            Assert.DoesNotContain(profile, error.Message);
        }
        finally
        {
            SessionTestFolders.Delete(profile);
        }
    }
}

/// <summary>The web interface with saved sessions: the choice appears only when there are sessions, and it changes what the form offers.</summary>
public class SavedSessionUiTests
{
    private static async Task AssertAccessibleAsync(UiBrowser ui, string state)
    {
        var problems = await ui.AxeProblemsAsync();
        Assert.True(problems.Length == 0, $"Accessibility problems in the state '{state}':\n{problems}");
    }

    private static async Task SignInAsync(UiBrowser ui, string origin)
    {
        await ui.GoToAsync(origin + "/");
        await ui.WaitUntilAsync("!document.getElementById('signin').hidden");
        await ui.FillAsync("#key", ApiFixture.Key);
        await ui.ClickAsync("#signin-form button[type=submit]");
        await ui.WaitUntilAsync("!document.getElementById('app').hidden");
    }

    [BrowserFact]
    public async Task Without_saved_sessions_the_choice_is_not_shown()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        var origin = api.Client.BaseAddress!.ToString().TrimEnd('/');
        await using var ui = await UiBrowser.StartAsync();

        await SignInAsync(ui, origin);
        await ui.WaitUntilAsync("document.querySelectorAll('.page-row').length === 1");

        Assert.Equal("true", await ui.EvalAsync("document.getElementById('session-box').hidden"));
        Assert.Equal("false", await ui.EvalAsync("document.getElementById('crawl-box').hidden"));
    }

    [BrowserFact]
    public async Task Choosing_a_saved_session_turns_off_following_links_changes_the_hints_and_takes_the_scan_to_the_session()
    {
        var root = SessionTestFolders.Profiles(("timelu-dev", SessionTestFolders.Json("Dev account", "93.184.216.34")));
        try
        {
            var runner = new FakeRunner();
            await using var api = await ApiFixture.StartAsync(runner, options => options.ProfilesDir = root);
            var origin = api.Client.BaseAddress!.ToString().TrimEnd('/');
            await using var ui = await UiBrowser.StartAsync();

            await SignInAsync(ui, origin);
            await ui.WaitUntilAsync("!document.getElementById('session-box').hidden");
            Assert.Equal("timelu-dev (93.184.216.34)", await ui.EvalAsync("document.getElementById('session').options[1].text"));
            Assert.Equal("", await ui.EvalAsync("document.getElementById('session').value"));
            await AssertAccessibleAsync(ui, "saved session choice, none chosen");

            // Following links was ticked before the session was chosen: choosing the session turns it off and hides it.
            await ui.ClickAsync("#crawl");
            await ui.FillAsync("#session", "timelu-dev");
            await ui.WaitUntilAsync("document.getElementById('crawl-box').hidden");
            Assert.Equal("false", await ui.EvalAsync("String(document.getElementById('crawl').checked)"));
            Assert.Contains("these hosts: 93.184.216.34", await ui.TextAsync("#session-detail"));
            Assert.Contains("must be on one of these hosts: 93.184.216.34", await ui.TextAsync("#page-url-hint-1"));
            Assert.Contains("only waitFor is allowed", await ui.EvalAsync("document.getElementById('page-steps-hint-1').textContent"));
            await AssertAccessibleAsync(ui, "saved session chosen");

            // A page added afterwards gets the hints of the session too.
            await ui.ClickAsync("#add-page");
            await ui.WaitUntilAsync("document.querySelectorAll('.page-row').length === 2");
            Assert.Contains("only waitFor is allowed", await ui.EvalAsync("document.getElementById('page-steps-hint-2').textContent"));
            await ui.ClickAsync(".page-row:nth-of-type(2) button.remove");
            await ui.WaitUntilAsync("document.querySelectorAll('.page-row').length === 1");

            // Back to none: following links and the old hints return.
            await ui.FillAsync("#session", "");
            await ui.WaitUntilAsync("!document.getElementById('crawl-box').hidden");
            Assert.Contains("Only public addresses", await ui.TextAsync("#page-url-hint-1"));
            Assert.Contains("click, fill, press or waitFor", await ui.EvalAsync("document.getElementById('page-steps-hint-1').textContent"));

            await ui.FillAsync("#session", "timelu-dev");
            await ui.FillAsync("#page-url-1", "https://93.184.216.34/app");
            await ui.ClickAsync("#start");
            await ui.WaitUntilAsync("location.pathname === '/scan' && !document.getElementById('results').hidden");

            var config = Assert.Single(runner.Calls);
            Assert.Equal(Path.Combine(root, "timelu-dev", "browser"), config.Browser.ProfileDir);
            Assert.Null(config.Crawl);
            Assert.True(config.Browser.Redact);
            Assert.Equal("false", await ui.EvalAsync("String(document.getElementById('scan-note').hidden)"));
            Assert.Contains("text of the pages was left out", await ui.TextAsync("#scan-note"));
            await AssertAccessibleAsync(ui, "results of a scan with a saved session");
        }
        finally
        {
            SessionTestFolders.Delete(root);
        }
    }

    [BrowserFact]
    public async Task A_scan_without_a_saved_session_shows_no_note()
    {
        await using var api = await ApiFixture.StartAsync(new FakeRunner());
        var origin = api.Client.BaseAddress!.ToString().TrimEnd('/');
        await using var ui = await UiBrowser.StartAsync();

        await SignInAsync(ui, origin);
        await ui.FillAsync("#page-url-1", "https://93.184.216.34/");
        await ui.ClickAsync("#start");
        await ui.WaitUntilAsync("location.pathname === '/scan' && !document.getElementById('results').hidden");

        Assert.Equal("true", await ui.EvalAsync("String(document.getElementById('scan-note').hidden)"));
    }
}

/// <summary>A key pasted from a chat often has a space or a line break around it; that must not lock a person out.</summary>
public class SignInKeyTests
{
    private static async Task<HttpStatusCode> SignInAsync(ApiFixture api, string key)
    {
        using var client = new HttpClient { BaseAddress = api.Client.BaseAddress };
        client.DefaultRequestHeaders.Add("X-A11y-Client", "ui");
        return (await client.PostAsync("/api/session", ApiFixture.Json(new { key }))).StatusCode;
    }

    [Theory]
    [InlineData(" {0}")]
    [InlineData("{0} ")]
    [InlineData("\t{0}\r\n")]
    public async Task A_key_with_spaces_or_a_line_break_around_it_is_accepted(string pattern)
    {
        await using var api = await ApiFixture.StartAsync();

        Assert.Equal(HttpStatusCode.OK, await SignInAsync(api, string.Format(pattern, ApiFixture.Key)));
    }

    [Fact]
    public async Task A_wrong_key_is_still_refused_with_or_without_spaces_and_a_space_inside_the_key_is_wrong()
    {
        await using var api = await ApiFixture.StartAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, await SignInAsync(api, "nope"));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInAsync(api, " nope "));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInAsync(api, ApiFixture.Key.Insert(5, " ")));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInAsync(api, "   "));
    }
}
