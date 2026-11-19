using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using A11y.Core.Analysis;
using A11y.Core.Guide;
using A11y.Core.Manual;
using A11y.Core.Models;
using A11y.Core.Reporting;

namespace A11y.Api;

public sealed record SignInRequest(string? Key);

public sealed record ScanLinks(string Self, string Report, string FindingsCsv, string ScanJson, string ManualReview);

public sealed record ScanSummary(
    int Pages,
    int PagesScanned,
    int FailedRules,
    int Places,
    IReadOnlyDictionary<string, int> RulesByImpact,
    int NeedsReview,
    double HoursLow,
    double HoursHigh,
    decimal CostLow,
    decimal CostHigh,
    string Currency,
    bool ManualReviewIncluded);

public sealed record ScanStatusResponse(
    string Id,
    string Name,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    string? Error,
    ScanSummary? Summary,
    ScanLinks Links,
    bool SavedSession);

/// <summary>Builds the web application. Tests call it with a fake runner and a temporary folder.</summary>
public static class ApiHost
{
    public static WebApplication Create(ApiOptions options, IScanRunner? runner = null)
    {
        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            throw new InvalidOperationException("The service needs an API key (A11Y_API_KEY). It will not run open.");
        }

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = options.MaxBodyBytes;
        });
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(new ScanStore(options.DataDir, options.MaxStoredScans));
        builder.Services.AddSingleton(new ScanQueue(options.QueueCapacity));
        builder.Services.AddSingleton(new SessionStore(TimeSpan.FromHours(8)));
        builder.Services.AddSingleton(new LoginThrottle());
        builder.Services.AddSingleton(new SessionProfiles(options.ProfilesDir, options.BlockedHosts));
        builder.Services.AddSingleton<IScanRunner>(runner ?? new BrowserScanRunner());
        builder.Services.AddHostedService<ScanWorker>();

        var app = builder.Build();
        var keyBytes = Encoding.UTF8.GetBytes(options.ApiKey);
        var sessions = app.Services.GetRequiredService<SessionStore>();
        var throttle = app.Services.GetRequiredService<LoginThrottle>();

        bool KeyMatches(string supplied)
        {
            var bytes = Encoding.UTF8.GetBytes(supplied);
            return bytes.Length == keyBytes.Length && CryptographicOperations.FixedTimeEquals(bytes, keyBytes);
        }

        bool FromTheInterface(HttpContext http) => http.Request.Headers["X-A11y-Client"] == "ui";

        app.Use(async (context, next) =>
        {
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["Cache-Control"] = "no-store";

            // The web pages, their scripts and /health are public; the API needs the key or a signed in session (the sign in endpoint checks the key itself).
            var path = context.Request.Path;
            var isProtected = path.StartsWithSegments("/api") && !path.Equals("/api/session", StringComparison.Ordinal);
            if (isProtected)
            {
                var viaKey = KeyMatches(context.Request.Headers["X-Api-Key"].ToString());
                var viaSession = !viaKey && sessions.IsValid(context.Request.Cookies[SessionStore.CookieName]);
                if (!viaKey && !viaSession)
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    await context.Response.WriteAsJsonAsync(new { error = "A valid X-Api-Key header or a signed in session is required." });
                    return;
                }

                // A cookie is sent by the browser on its own, even from another site. Changes made through a cookie therefore need a header
                // that another site cannot add without permission (there is no CORS), which closes cross-site request forgery.
                var changes = !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method);
                if (viaSession && changes && !FromTheInterface(context))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(new { error = "This request must come from the web interface." });
                    return;
                }
            }

            await next();
        });

        app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

        UiAssets.Map(app);

        app.MapGet("/api/session", (HttpContext http) =>
            Results.Json(new { signedIn = sessions.IsValid(http.Request.Cookies[SessionStore.CookieName]) }));

        app.MapPost("/api/session", async (HttpContext http, CancellationToken cancellationToken) =>
        {
            if (!FromTheInterface(http))
            {
                return Problem(StatusCodes.Status403Forbidden, "This request must come from the web interface.");
            }

            var client = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            if (throttle.IsLocked(client))
            {
                http.Response.Headers.RetryAfter = "60";
                return Problem(StatusCodes.Status429TooManyRequests, "Too many wrong keys. Try again in a minute.");
            }

            SignInRequest? body;
            try
            {
                body = await http.Request.ReadFromJsonAsync<SignInRequest>(ScanConfig.JsonOptions, cancellationToken);
            }
            catch (JsonException)
            {
                return Problem(StatusCodes.Status400BadRequest, "The body is not valid JSON.");
            }

            // A key copied from a chat often comes with a space or a line break at the end.
            if (body?.Key is null || !KeyMatches(body.Key.Trim()))
            {
                throttle.RecordFailure(client);
                await Task.Delay(300, cancellationToken);
                return Problem(StatusCodes.Status401Unauthorized, "That key was not accepted.");
            }

            throttle.Reset(client);
            http.Response.Cookies.Append(SessionStore.CookieName, sessions.Create(), new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Secure = http.Request.IsHttps,
                MaxAge = sessions.Lifetime,
                Path = "/",
            });
            return Results.Json(new { signedIn = true });
        });

        app.MapDelete("/api/session", (HttpContext http) =>
        {
            if (!FromTheInterface(http))
            {
                return Problem(StatusCodes.Status403Forbidden, "This request must come from the web interface.");
            }

            sessions.Remove(http.Request.Cookies[SessionStore.CookieName]);
            http.Response.Cookies.Delete(SessionStore.CookieName, new CookieOptions { Path = "/" });
            return Results.Json(new { signedIn = false });
        });

        // How to test each criterion by hand, and how much of it the engine can decide. Nothing in it comes from a client.
        app.MapGet("/api/guide", (HttpContext http) =>
        {
            var version = http.Request.Query["version"].FirstOrDefault() ?? WcagTarget.Default.Version;
            var level = http.Request.Query["level"].FirstOrDefault() ?? WcagTarget.Default.Level;
            var invalid = WcagTarget.Check(version, level);
            return invalid is not null
                ? Problem(StatusCodes.Status400BadRequest, invalid)
                : Results.Json(GuideResponse(WcagGuide.Summarize(WcagTarget.Create(version, level))));
        });

        // The saved sessions a scan may use: only their name, the hosts they are for and when they were signed in. Never a folder or a cookie.
        app.MapGet("/api/profiles", (SessionProfiles profiles) => Results.Json(profiles.List()
            .Select(profile => new { name = profile.Name, hosts = profile.AllowedHosts, note = profile.Note, lastSignInAt = profile.LastSignInAt })
            .ToList()));

        app.MapGet("/api/scans", (ScanStore store) => Results.Json(store.List(50).Select(ToResponse).ToList()));

        app.MapPost("/api/scans", async (HttpContext http, ScanStore store, ScanQueue queue, SessionProfiles profiles, CancellationToken cancellationToken) =>
        {
            ScanRequest? request;
            try
            {
                request = await http.Request.ReadFromJsonAsync<ScanRequest>(ScanConfig.JsonOptions, cancellationToken);
            }
            catch (JsonException)
            {
                return Problem(StatusCodes.Status400BadRequest, "The body is not valid JSON for a scan request.");
            }

            if (request is null)
            {
                return Problem(StatusCodes.Status400BadRequest, "The body is empty.");
            }

            var problem = request.Validate(options, profiles);
            if (problem is not null)
            {
                return Problem(StatusCodes.Status400BadRequest, problem);
            }

            foreach (var page in request.Pages!)
            {
                var refusal = await UrlPolicy.CheckAsync(page.Url, options.AllowPrivateNetworks, cancellationToken);
                if (refusal is not null)
                {
                    return Problem(StatusCodes.Status400BadRequest, $"Page '{page.Name}': {refusal}");
                }
            }

            ScanConfig config;
            try
            {
                config = request.ToConfig(options, profiles);
            }
            catch (UserFacingException error)
            {
                return Problem(StatusCodes.Status400BadRequest, error.Message);
            }

            var job = store.Create(config);
            if (!queue.TryEnqueue(job.Id))
            {
                store.Remove(job.Id);
                http.Response.Headers.RetryAfter = "60";
                return Problem(StatusCodes.Status429TooManyRequests, "Too many scans are waiting. Try again later.");
            }

            http.Response.Headers.Location = $"/api/scans/{job.Id}";
            return Results.Json(ToResponse(job), statusCode: StatusCodes.Status202Accepted);
        });

        app.MapGet("/api/scans/{id}", (string id, ScanStore store) =>
            store.TryGet(id, out var job) ? Results.Json(ToResponse(job)) : NotFound());

        app.MapGet("/api/scans/{id}/report", (string id, ScanStore store, HttpContext http) =>
            Download(id, store, http, OutputWriter.ReportFile, "text/html; charset=utf-8", inline: true));

        app.MapGet("/api/scans/{id}/findings.csv", (string id, ScanStore store, HttpContext http) =>
            Download(id, store, http, OutputWriter.CsvFile, "text/csv; charset=utf-8", inline: false));

        app.MapGet("/api/scans/{id}/scan.json", (string id, ScanStore store, HttpContext http) =>
            Download(id, store, http, OutputWriter.ScanFile, "application/json; charset=utf-8", inline: false));

        // What the manual review form needs: the review already saved, or a new checklist with one entry per scanned page.
        app.MapGet("/api/scans/{id}/manual-review", (string id, ScanStore store) =>
        {
            if (!store.TryGet(id, out var job))
            {
                return NotFound();
            }

            return job.Status == ScanStatus.Completed
                ? Results.Json(job.Manual ?? ManualReview.CreateTemplate(job.Config), ScanConfig.JsonOptions)
                : Problem(StatusCodes.Status409Conflict, "The scan is not finished yet.");
        });

        app.MapPut("/api/scans/{id}/manual-review", async (string id, HttpContext http, ScanStore store, CancellationToken cancellationToken) =>
        {
            if (!store.TryGet(id, out var job))
            {
                return NotFound();
            }

            if (job.Status != ScanStatus.Completed || job.Result is null)
            {
                return Problem(StatusCodes.Status409Conflict, "The scan is not finished yet.");
            }

            ManualReview? manual;
            try
            {
                manual = await http.Request.ReadFromJsonAsync<ManualReview>(ScanConfig.JsonOptions, cancellationToken);
                manual?.Validate();
            }
            catch (JsonException)
            {
                return Problem(StatusCodes.Status400BadRequest, "The body is not valid JSON for a manual review.");
            }
            catch (InvalidOperationException error)
            {
                return Problem(StatusCodes.Status400BadRequest, error.Message);
            }

            if (manual is null)
            {
                return Problem(StatusCodes.Status400BadRequest, "The body is empty.");
            }

            if (manual.Flows.Count > 50 || manual.Flows.Any(flow => flow.Checks.Count > 100 || flow.Findings.Count > 200))
            {
                return Problem(StatusCodes.Status400BadRequest, "The manual review is too large.");
            }

            // Two clients sending a manual review for the same scan at once must not write the same files at the same time.
            lock (job)
            {
                job.Manual = manual;
                manual.Save(Path.Combine(job.Folder, "manual-review.json"));
                job.Estimate = OutputWriter.Write(job.Result, manual, job.Config, job.Folder).Estimate;
            }

            return Results.Json(ToResponse(job));
        });

        return app;
    }

    private static IResult Problem(int status, string message) => Results.Json(new { error = message }, statusCode: status);

    private static object GuideResponse(GuideSummary summary) => new
    {
        target = new { version = summary.Target.Version, level = summary.Target.Level },
        officialCriteria = summary.OfficialCriteria,
        inGuide = summary.InGuide,
        notInGuide = summary.NotInGuide,
        withAutomaticRule = summary.WithAutomaticRule,
        byHandOnly = summary.ByHandOnly,
        byCoverage = summary.ByCoverage,
        evidence = WcagGuide.Evidence,
        criteria = summary.Criteria.Select(criterion => new
        {
            criterion.Id,
            criterion.Name,
            criterion.Level,
            criterion.Since,
            criterion.RemovedIn,
            criterion.Principle,
            criterion.Guideline,
            criterion.Coverage,
            CoverageLabel = Coverage.Label(criterion.Coverage),
            Automatic = criterion.HasAutomaticRule,
            criterion.Scope,
            criterion.Intent,
            criterion.HowToTest,
            criterion.Tools,
            criterion.PassWhen,
            criterion.FailWhen,
        }).ToList(),
    };

    private static IResult NotFound() => Problem(StatusCodes.Status404NotFound, "There is no scan with that id.");

    private static IResult Download(string id, ScanStore store, HttpContext http, string file, string contentType, bool inline)
    {
        if (!store.TryGet(id, out var job))
        {
            return NotFound();
        }

        if (job.Status != ScanStatus.Completed)
        {
            return Problem(StatusCodes.Status409Conflict, "The scan is not finished yet.");
        }

        // The report is one self-contained page with no script: say so to the browser, in case a scanned site put something strange in it.
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'";
        if (!inline)
        {
            http.Response.Headers.ContentDisposition = $"attachment; filename=\"{file}\"";
        }

        return Results.File(Path.Combine(job.Folder, file), contentType);
    }

    private static ScanStatusResponse ToResponse(ScanJob job)
    {
        var self = $"/api/scans/{job.Id}";
        return new ScanStatusResponse(
            job.Id,
            job.Config.Name,
            job.Status.ToString().ToLowerInvariant(),
            job.CreatedAt,
            job.StartedAt,
            job.FinishedAt,
            job.Error,
            Summarize(job),
            new ScanLinks(self, $"{self}/report", $"{self}/findings.csv", $"{self}/scan.json", $"{self}/manual-review"),
            job.Config.Browser.ProfileDir is not null);
    }

    private static ScanSummary? Summarize(ScanJob job)
    {
        if (job.Result is null || job.Estimate is null)
        {
            return null;
        }

        var scan = job.Result;
        var byImpact = new[] { Impact.Critical, Impact.Serious, Impact.Moderate, Impact.Minor }
            .ToDictionary(impact => impact.ToString().ToLowerInvariant(), impact => scan.Findings.Count(f => f.Impact == impact));

        return new ScanSummary(
            scan.Pages.Count,
            scan.Pages.Count(page => page.Succeeded),
            scan.Findings.Count,
            scan.Findings.Sum(f => f.InstanceCount),
            byImpact,
            scan.NeedsReview.Count,
            job.Estimate.HoursLow,
            job.Estimate.HoursHigh,
            job.Estimate.CostLow,
            job.Estimate.CostHigh,
            job.Estimate.Currency,
            job.Manual is not null);
    }
}
