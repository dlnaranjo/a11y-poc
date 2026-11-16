# a11y-poc

A proof of concept for an accessibility audit service. You give it pages and flows; it opens them in a real browser, checks them with axe-core, groups the findings by WCAG criterion, estimates the effort and cost to fix them, merges the manual review that a person makes with a screen reader, and produces an accessible report plus a file ready to import into Azure DevOps.

The idea behind it: automatic tools find only part of the accessibility problems, so the product is the combination of a fast automatic scan, an effort estimate, and the manual review with a screen reader that nothing replaces. This repository is a one-month-at-most proof of concept to find out whether that is worth building. See `docs/architecture.md` for what a full service would look like.

Status: a web interface and an HTTP API with an in-process queue. No database and no monitoring yet.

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
- **New scan**: a name, one or more pages (each with an address and, optionally, steps to run before the scan), whether to include best practices, and the hourly rate for the estimate. Mistakes are listed in an error summary that takes the focus, with links to the fields.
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

## The API

Everything the interface does goes through the API, so it can be used from scripts too. Send the key in the `X-Api-Key` header.

| Endpoint | What it does |
| --- | --- |
| `POST /api/scans` | Asks for a scan. Body: `name`, `pages[]` (with optional `steps`), optional `tags`, `rateCard`, `maxInstancesPerFinding` (see `samples/w3c-bad.request.json`). Answers 202 with the id; 429 when the queue is full |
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
- A request cannot choose the browser: the browser, its path, headless mode and the timeouts belong to the operator (`A11Y_BROWSER_CHANNEL`, `A11Y_BROWSER_PATH`).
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
- `robots.txt` is not consulted: scan only sites you own or have written permission to test.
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
