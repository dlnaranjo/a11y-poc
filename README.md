# a11y-poc

A proof of concept for an accessibility audit service. You give it pages and flows; it opens them in a real browser, checks them with axe-core, groups the findings by WCAG criterion, estimates the effort and cost to fix them, merges the manual review that a person makes with a screen reader, and produces an accessible report plus a file ready to import into Azure DevOps.

The idea behind it: automatic tools find only part of the accessibility problems, so the product is the combination of a fast automatic scan, an effort estimate, and the manual review with a screen reader that nothing replaces. This repository is a one-month-at-most proof of concept to find out whether that is worth building. See `docs/architecture.md` for what a full service would look like.

Status: a web interface and an HTTP API with an in-process queue, a choice of WCAG version and level, a crawl that finds more pages by following links, and a manual test guide for the criteria that no tool can decide. No database and no monitoring yet.

## What you need

- .NET 8 SDK
- Microsoft Edge or Google Chrome installed (the service drives the browser you already have; nothing is downloaded at run time)

## Quick start

```powershell
./scripts/start.ps1
```

It starts the service on this machine only (`http://127.0.0.1:5088`), prints a random API key for the run, and opens the web interface. Type the key on the sign in page. Press Ctrl+C in the window to stop.

To use your own key, set `A11Y_API_KEY` first. The service never runs without a key.

## The web interface

Plain HTML, CSS and JavaScript embedded in the service: no framework, no third-party code, no inline script. It is built to meet WCAG 2.2 AA and a test scans every page, in every state, with the same engine as the product.

- **Sign in** with the API key. The key is checked once and exchanged for a session cookie (HttpOnly, SameSite=Strict); the page never stores it. Too many wrong keys from one address are refused for a minute.
- **New scan**: a name, one or more pages (each with an address and, optionally, steps to run before the scan), whether to also scan the pages they link to (see "Finding more pages"), whether to include best practices, and the hourly rate for the estimate. Mistakes are listed in an error summary that takes the focus, with links to the fields.
- **A scan**: shows its progress, then the summary, the estimate, the findings (with where each one failed and how to fix it), and links to the report, the Azure DevOps CSV and the raw result.
- **Manual review**: one section per page with the 14 checks a person answers with a screen reader and the keyboard (each tied to a WCAG criterion), and the findings they add. Saving it rebuilds the report and the estimate.
- Screen reader behavior: one `h1` per page, landmarks, a skip link, labelled fields, tables with captions, a polite live region that announces changes of state without moving focus, and focus moved to where the user needs it after adding or removing things.

## Flows

A page can be a flow: its steps run after the page loads and before the scan, so problems that only appear after typing or clicking are found. In the form, the steps are a JSON list:

```json
[
  { "action": "fill", "selector": "#query", "value": "shoes" },
  { "action": "click", "selector": "#go" },
  { "action": "waitFor", "selector": "#results" }
]
```

Actions: `click`, `fill`, `press` and `waitFor`, each with a CSS selector; `fill` and `press` need a `value`. A value may say `${A11Y_STEP_NAME}`, which reads that environment variable of the service, so a test account password never has to be typed in a request. Only variables that start with `A11Y_STEP_` can be read, and the operator creates them on purpose.

## WCAG version and level

A scan is checked against one WCAG version (2.0, 2.1 or 2.2) and one level (A, AA or AAA). The default is 2.2 AA, which is what laws and public tenders ask for most often. A level includes the lower ones (AA means A and AA) and a version includes the earlier ones (2.2 means 2.0, 2.1 and 2.2). In the form these are two lists under "Rules"; in the API it is `target`:

```json
"target": { "version": "2.2", "level": "AA" }
```

The target is turned into the tags of axe-core, so the engine runs only the rules that belong to it. Any `tags` in the request are added on top (for example `best-practice`); without a `target`, `tags` is the whole selection, as before. The report and `scan.json` say which target was asked for.

Two limits, both honest ones. Level AAA includes A and AA, but axe-core 4.10.2 has only three AAA rules, so most of AAA can only be checked by hand. And WCAG 2.2 level A adds two criteria (3.2.6 and 3.3.7) for which the engine has no rule, so the rules that run for 2.2 A are the same as for 2.1 A.

## Manual test guide

An automatic scan decides only part of the criteria. The engine has at least one rule for 23 of the 55 criteria of WCAG 2.2 A and AA, and for most of those the rule checks only that something exists, not that it is good. The guide covers the rest: for each criterion of levels A and AA (56 entries, counting 4.1.1 Parsing, which WCAG 2.2 removed) it says what the criterion means, how to test it by hand step by step, which tools to use, when it passes and when it fails, and how much of it the engine can decide:

- **engine**: the engine decides most of it (for example 1.4.3 contrast, 4.1.2 name, role, value).
- **partial**: the engine only checks that something exists (for example 1.1.1: an image has alternative text, not that it is good).
- **exploration**: no rule, but a tool that clicks, tabs and resizes the page could check it (for example 1.4.10 reflow, 2.4.7 focus visible).
- **judgment**: no rule, it needs a person's judgment (for example 1.3.2 meaningful sequence, 4.1.3 status messages).
- **multipage**: no rule, it needs several pages compared or a whole process followed (for example 3.2.3 consistent navigation, 3.3.8 accessible authentication).

It is in the interface (`/guide`, with a choice of version, level and "only what has no automatic rule") and in the API (`GET /api/guide?version=2.2&level=AA`). The report of every scan includes a section "What this scan can and cannot tell you" with the same classification for the target it was run for. The classification was made by reading the criteria and counting the rules of the engine, and a test asks the engine itself for its rules, so if axe-core is updated and gains or loses a rule the guide cannot go on saying something that is no longer true. The AAA criteria are not written yet.

The guide is a file, `src/A11y.Core/Guide/wcag-guide.json`, so it can be corrected and extended without touching code.

## Finding more pages

Listing every page of a site is slow, so a scan can follow links. Tick "Also scan the pages that these pages link to", or add `crawl` to the API request:

```json
"crawl": { "maxPages": 12, "maxDepth": 2, "maxPagesPerTemplate": 2, "stayInFolder": true, "excludePaths": ["/admin"] }
```

- **maxPages**: the most pages in total, counting the pages you listed (default 20, at most 30 unless the operator raises `MaxCrawlPages`).
- **maxDepth**: how many links away from a listed page (default 2, at most 4). The nearest pages are scanned first.
- **maxPagesPerTemplate**: how many pages of the same kind to scan (default 2). `/product/12` and `/product/13` are the same kind, and so are `/list?page=1` and `/list?page=2`: a site with a thousand products would otherwise fill the scan with one page, and pages of the same kind share their problems.
- **stayInFolder**: only follow addresses inside the folder of a listed page (`/docs/guide/start.html` keeps the crawl inside `/docs/guide/`). Without it the crawl may go anywhere on the same site, which from a page deep in a big site means the whole site.
- **excludePaths**: beginnings of paths not to follow, such as `/admin`.

Rules that are always on, because they protect the site that is scanned:

- It stays on the sites of the pages you listed (same scheme, host and port). A listed page that redirects to another name, such as `example.com` to `www.example.com`, makes that name part of the site.
- It reads the site's `robots.txt` (RFC 9309) and does not follow what it forbids. The group that names `A11yPoc` wins over the group for everyone; the longest matching rule decides; `Crawl-delay` is honoured up to 10 seconds. A site whose `robots.txt` cannot be read because the server fails is left alone, and a site without one is open. The pages you list yourself are always scanned: asking for a page is your decision, and you must own the site or have permission.
- It does not follow downloads (PDF, images, archives, office files) or links that do something when opened (sign out, delete, unsubscribe).
- Every request says who is asking: the browser's own user agent with `A11yPoc/0.1` added. The operator can put contact details in it with `A11Y_USER_AGENT_SUFFIX` (for example `A11yPoc/0.1 (+mailto:audits@your-company.example)`), which is a good idea before scanning sites that are not yours.
- It leaves a pause between pages, and a crawl stops starting pages shortly before the service's time limit (`MaxScanSeconds`), so a long crawl ends with the pages it has instead of losing them.

Each page of the result says how many links it is from a listed page (`depth`) and which page linked to it (`foundOn`) in `scan.json`. Pages found by following links are named with their path. The crawler counts why links were not followed (another site, robots.txt, too many pages of one kind, and so on), but the report and the interface do not show it yet.

What the crawl does not do: it does not sign in, fill forms or click buttons (use steps on a listed page for that), it does not read `sitemap.xml`, and it only finds links that are in the page after it loads, not pages that exist but are not linked.

## Pages that need a sign-in (saved sessions)

Some pages only exist for a signed-in person. The scanner never types a password and never handles a code from a phone: you sign in once, by hand, and the scanner reuses that sign-in. This works with any sign-in, Microsoft included, because the scanner never sees how you signed in, only the browser profile that results.

1. Run the script. It opens a normal, visible Chrome window with a profile folder of its own on the address you give:

   ```powershell
   ./scripts/sign-in.ps1 -Name timelu-dev -Url https://timelu.azurewebsites.net -Note "Timelu DEV"
   ```

   Sign in as you always do (for Microsoft, answer Yes to "Stay signed in?"), check that you see the application, and close all the Chrome windows of that profile. Closing is what saves the sign-in. The script then writes `profile.json` next to the profile with the hosts the session may be used on (by default the host of the address).
2. Start the service. `scripts/start.ps1` reads the same folder (`A11Y_PROFILES_DIR`, default `%LOCALAPPDATA%\a11y-poc\profiles`). The new scan form then offers a "Saved session" choice, and `GET /api/profiles` lists the sessions. In a request, `"profile": "timelu-dev"` selects one.
3. When a scan says the saved session is not signed in, run the script again: the application or Microsoft ended the session (a single page application usually renews its tokens for about a day without you, and the sign-in site keeps you signed in for longer when you answered Yes to "Stay signed in?").

A scan with a saved session is careful on purpose, because it acts with the identity of a real person on a real application. The scanner itself changes nothing (it never clicks or types), but the application may do things of its own when a page loads, and every listed page is a full page load (see the last point):

- It opens only the pages you list, once each, with a pause of at least two seconds between them (`ProfileDelayMs`). It does not follow links, and at most 10 pages per scan (`MaxProfilePages`).
- It never clicks or types: the only steps allowed are `waitFor`. Use one to wait for something that is on the page only when you are signed in, for example `[{"action":"waitFor","selector":"nav"}]`. If it never appears the page fails, instead of reporting the application's own sign-in screen as a scanned page.
- Every page must be on a host of the profile, over https. A page that ends on another host, such as the Microsoft sign-in page, is reported as "not signed in" and is not scanned. Hosts in `A11Y_BLOCKED_HOSTS` are refused whatever `profile.json` says: set it to production, so a saved session can never reach it (`start.ps1` and `sign-in.ps1` default to the NTSprint production hosts).
- The text of the pages is left out of what is kept. The report and `scan.json` keep which element failed, which rule and which criterion, but the HTML snippet of each element has no text between tags and no attribute value except small harmless ones (`role`, `type`, `tabindex`, `aria-expanded` and the like), and what the engine quotes in its messages is removed. A signed-in page can show names and amounts, and the reports can be opened by everyone who has the key.
- The folder holds cookies that are as good as a password. It lives outside the repository and outside `A11Y_DATA_DIR`, no endpoint gives it, and the person who runs the service decides which sessions exist. Anyone who has the API key can make the service scan the pages of a session, so protect the key as you would the account, and do not leave a tunnel to the service open while a session exists that you do not want others to use. Delete the folder to forget a session.
- Only one browser can use a profile at a time. If the sign-in window is still open, the scan fails with a message that says so.
- Know what the application does when a page loads, and tell its owners before scanning production. Many applications sign the person in again on every full page load, and some answer by ending the person's other sessions or by recording a login event that other people can see. Read the sign-in code of the application first; one page listed is one load. Scan as few pages as the question needs, and prefer a test account or a test environment.

## The API

Everything the interface does goes through the API, so it can be used from scripts too. Send the key in the `X-Api-Key` header.

| Endpoint | What it does |
| --- | --- |
| `POST /api/scans` | Asks for a scan. Body: `name`, `pages[]` (with optional `steps`), optional `target`, `tags`, `rateCard`, `maxInstancesPerFinding`, `crawl`, `profile` (see `samples/w3c-bad.request.json`, "WCAG version and level", "Finding more pages" and "Pages that need a sign-in"). Answers 202 with the id; 429 when the queue is full |
| `GET /api/profiles` | The saved sessions a scan may use: name, hosts, note and when it was signed in. Never a folder or a cookie |
| `GET /api/guide` | The manual test guide for a target: `?version=2.2&level=AA` (the default). Each criterion with how to test it and how much of it the engine decides |
| `GET /api/scans` | The newest scans first |
| `GET /api/scans/{id}` | Status (`queued`, `running`, `completed`, `failed`) and, when done, a summary with the estimate |
| `GET /api/scans/{id}/report` | The HTML report |
| `GET /api/scans/{id}/findings.csv` | The Azure DevOps import file |
| `GET /api/scans/{id}/scan.json` | The raw result |
| `GET /api/scans/{id}/manual-review` | The saved manual review, or a new checklist with one entry per page |
| `PUT /api/scans/{id}/manual-review` | Saves the manual review (see `samples/manual-review.sample.json`, which has example data, not a real review) and rebuilds the report and the estimate |
| `GET /health` | No key needed |

```powershell
$key = "<your key>"
$scan = Invoke-RestMethod -Method Post -Uri http://127.0.0.1:5088/api/scans -Headers @{ 'X-Api-Key' = $key } `
  -ContentType 'application/json' -Body (Get-Content samples/w3c-bad.request.json -Raw)
Invoke-RestMethod -Uri "http://127.0.0.1:5088$($scan.links.self)" -Headers @{ 'X-Api-Key' = $key }
```

Scans run one at a time, in the order asked. Results are written under `A11Y_DATA_DIR` (default `./data`); the index of scans lives in memory, so a restart forgets the ids. The newest 200 finished scans are kept.

### Security

A service that opens addresses on request is a way to reach machines the client cannot reach, so it is deliberately strict:

- Only `http` and `https` to public addresses. Loopback, private, link-local (including the cloud metadata address), shared and reserved ranges are refused, in any spelling, as are addresses with a user name or password. `A11Y_ALLOW_PRIVATE_NETWORKS=true` lifts this on purpose, for tests or your own internal sites.
- A request cannot choose the browser: the browser, its path, headless mode and the timeouts belong to the operator (`A11Y_BROWSER_CHANNEL`, `A11Y_BROWSER_PATH`). With no channel named, Chrome is preferred over Edge.
- On Windows the scanner browser runs on a desktop of its own and inside a job (`A11Y_HIDDEN_DESKTOP=false` turns the desktop off, only to watch the browser work). Its windows are then never on the desktop of the person using the machine: not in Alt+Tab, not in the taskbar, and a screen reader such as JAWS does not follow them. The job closes every browser process when the scan ends.
- `${NAME}` in a step can only read variables that start with `A11Y_STEP_`. Otherwise a client could type the API key into a page it controls.
- Limits: 20 pages per scan, 20 steps per page, 1 MB per request, 50 scans waiting, 10 minutes per scan. The key is compared in constant time. The request, which may hold step values, is never written to disk, and a failed scan gives a generic error; the details go to the log.
- Changes made through the session cookie need a header that another site cannot add, which closes cross-site request forgery. The pages are served with a strict content security policy and cannot be framed.
- Known limits: the address check covers what was submitted. It does not stop a public page from redirecting to a private address, and a name can change after it was checked (DNS rebinding). Run it in a network where it cannot reach anything sensitive. There is one key and no users.

## The estimate

Each failed rule costs a fixed part (find the cause, fix the component) plus a small part for each place where it failed, capped so a shared component does not inflate it. Fix hours plus retest plus the manual review give a low end; the high end adds a contingency percentage. Cost is hours times the hourly rate.

**The defaults in `RateCard` are placeholders, not market data.** They exist so the first report has figures. The point of the pilot is to calibrate them by comparing the estimate with the hours really spent.

## Limits

- Automatic checks find only part of the problems; a report with no failures is not a certificate of conformance. The report says so.
- Cross-origin frames that run in another process are not analysed. Pages that need a login need steps with `${A11Y_STEP_...}` credentials; the service never stores them.
- `robots.txt` is respected only for the pages found by following links, never for the pages you list: scan only sites you own or have written permission to test.
- The interface and the report are in English. The estimate rate card is a placeholder until calibrated.

## Tests

```powershell
dotnet test
```

The logic (WCAG tag reading, grouping, the estimate worked out by hand, the CSV, the manual review), the API (keys, sessions, refused addresses, limits, the queue, what is never written or shown) and the web interface, in a real browser: every page in every state is scanned with WCAG 2.2 AA and the best practice rules and must come back clean, and the flows (sign in, error summaries, focus, adding and removing pages and findings, saving the manual review) are exercised. The browser tests are skipped on a machine with no Edge or Chrome. A test proves the accessibility check can fail, by running it on a page that has problems.

## Notes

- The service drives the browser through the Chrome DevTools Protocol with a small client of its own (`src/A11y.Scanner/Cdp`), instead of a browser automation package. This kept the dependencies to nothing but the axe-core script (see `THIRD-PARTY-NOTICES.md`).
- There used to be a command line tool; the web interface and the API replaced it. It is in the git history.
- No license has been chosen for this repository yet.
