# a11y-poc

A proof of concept for an accessibility audit service: scan pages and flows with a real browser and axe-core, group the findings by WCAG criterion, estimate the effort and cost to fix them, merge the results of a manual screen reader review, and produce an accessible report plus a file ready to import into Azure DevOps.

The idea behind it: automatic tools find only part of the accessibility problems, so the product is the combination of a fast automatic scan, an effort estimate, and the manual review with a screen reader that nothing replaces. This repository is a one-month-at-most proof of concept to find out whether that is worth building. See `docs/architecture.md` for what a full service would look like.

Status: a working command line tool and a small HTTP API with an in-process queue, 149 automated tests. No web interface, no monitoring and no database yet.

## What you need

- .NET 8 SDK
- Microsoft Edge or Google Chrome installed (the tool drives the browser you already have; nothing is downloaded at run time)

## Quick start

```powershell
dotnet build
dotnet run --project src/A11y.Cli -- scan --config samples/w3c-bad.scan.json --out out/w3c
```

That scans a demonstration site built on purpose to be inaccessible and writes three files into `out/w3c`:

- `report.html`: the report, which is itself built to meet WCAG 2.2 AA
- `findings.csv`: one Bug per failed rule, to import into Azure DevOps (Boards, Import work items)
- `scan.json`: the raw result, to build the report again without scanning

The terminal output is plain lines, one fact each, so it reads well with a screen reader.

Scan only sites you own or have written permission to test.

## Commands

```
a11y scan --config <scan.json> --out <folder> [--manual <manual-review.json>]
a11y report --scan <folder>/scan.json --out <folder> [--config <scan.json>] [--manual <manual-review.json>]
a11y manual-template --config <scan.json> --out <manual-review.json>
```

Exit codes: 0 when every page was scanned, 1 when some page could not be, 2 for a usage or configuration error. A failed page never stops the scan of the others.

## The API

```powershell
$env:A11Y_API_KEY = "<a long random value>"
dotnet run --project src/A11y.Api
```

It listens on `http://127.0.0.1:5088` only (loopback). To serve other machines, put it behind a reverse proxy that adds TLS. If `A11Y_API_KEY` is not set, the run uses a temporary key that is printed once; the service never runs open. Every endpoint except `/health` needs the key in the `X-Api-Key` header.

| Endpoint | What it does |
| --- | --- |
| `POST /api/scans` | Asks for a scan. Body: `name`, `pages[]` (with optional `steps`), optional `tags`, `rateCard`, `maxInstancesPerFinding`. Answers 202 with the id; 429 when the queue is full |
| `GET /api/scans/{id}` | Status (`queued`, `running`, `completed`, `failed`) and, when done, a summary with the estimate |
| `GET /api/scans/{id}/report` | The HTML report |
| `GET /api/scans/{id}/findings.csv` | The Azure DevOps import file |
| `GET /api/scans/{id}/scan.json` | The raw result |
| `PUT /api/scans/{id}/manual-review` | Adds the manual review (same JSON as the command line) and rebuilds the report and the estimate |
| `GET /health` | No key needed |

Scans run one at a time, in the order asked. Results are written under `A11Y_DATA_DIR` (default `./data`) and the index of scans lives in memory, so a restart forgets the ids.

Because a service that opens addresses on request is a way to reach machines the client cannot reach, it is deliberately strict:

- Only `http` and `https` to public addresses. Loopback, private, link-local (including the cloud metadata address), shared and reserved ranges are refused, as are addresses with a user name or password. `A11Y_ALLOW_PRIVATE_NETWORKS=true` lifts this on purpose, for tests or your own internal sites.
- A request cannot choose the browser: the browser, its path, headless mode and the timeouts belong to the operator (`A11Y_BROWSER_CHANNEL`, `A11Y_BROWSER_PATH`).
- `${NAME}` in a step can only read variables that start with `A11Y_STEP_`, which the operator creates on purpose (for example for a test account). Otherwise a client could type the API key into a page it controls.
- Limits: 20 pages per scan, 20 steps per page, 1 MB per request, 50 scans waiting, 10 minutes per scan. The key is compared in constant time. The request (which may hold step values) is never written to disk, and errors of a failed scan are generic; the details go to the log.
- Known limits: the address check covers what was submitted. It does not stop a public page from redirecting to a private address, and a name can change after it was checked (DNS rebinding). Run it in a network where it cannot reach anything sensitive.

## The config file

JSON; comments and trailing commas are allowed. See `samples/w3c-bad.scan.json`.

| Setting | Meaning |
| --- | --- |
| `name` | Name shown in the report |
| `pages[]` | Pages or flows: `name`, `url`, optional `steps` |
| `pages[].steps[]` | `click`, `fill`, `press` or `waitFor`, each with a CSS `selector`; `fill` and `press` need a `value` |
| `tags` | axe-core tags to run. Default: WCAG 2.0, 2.1 and 2.2 levels A and AA. Add `best-practice` for advice that is not WCAG |
| `browser` | `channel` (`msedge`, `chrome`, or empty for any installed), `executablePath`, `headless`, `timeoutMs`, `settleMs` |
| `delayMs` | Pause between pages |
| `rateCard` | The numbers behind the estimate (below) |
| `maxInstancesPerFinding` | How many failing elements per rule are listed in the report |

Secrets never go in the file: a step value or url may use `${ENV_NAME}`. A missing variable is an error, never an empty string, and step values are never printed or saved.

## Flows

A page can be a flow: the steps run after the page loads and before the scan, so problems that only appear after typing or clicking are found.

```json
{
  "name": "Search results",
  "url": "https://your-site.example/",
  "steps": [
    { "action": "fill", "selector": "#query", "value": "shoes" },
    { "action": "click", "selector": "#go" },
    { "action": "waitFor", "selector": "#results" }
  ]
}
```

## The estimate

Each failed rule costs a fixed part (find the cause, fix the component) plus a small part for each place where it failed, capped so a shared component does not inflate it. Fix hours plus retest plus the manual review give a low end; the high end adds a contingency percentage. Cost is hours times the hourly rate.

**The defaults in `RateCard` are placeholders, not market data.** They exist so the first report has figures. The point of the pilot is to calibrate them by comparing the estimate with the hours really spent.

## Manual review with a screen reader

```
a11y manual-template --config scan.json --out manual-review.json
```

writes a checklist per page or flow (keyboard, focus, headings and landmarks, labels, errors, status messages, dialogs, zoom, target size and more, each tied to a WCAG criterion). A person fills in the status of each check (`pass`, `fail`, `notApplicable`), notes, and any findings, with the screen reader and browser used. Then:

```
a11y report --scan out/scan.json --config scan.json --manual manual-review.json --out out
```

merges it: the report gets a manual review section, and the manual findings count in the estimate. `samples/manual-review.sample.json` shows the format with example data (not a real review).

## Limits

- Automatic checks find only part of the problems; a report with no failures is not a certificate of conformance. The report says so.
- Cross-origin frames that run in another process are not analysed. Pages that need a login need steps with `${ENV}` credentials; the tool never stores them.
- `robots.txt` is not consulted: scan only what you have permission to scan.
- The report is in English. The estimate rate card is a placeholder until calibrated.

## Tests

```powershell
dotnet test
```

149 tests: the logic (WCAG tag reading, grouping, the estimate worked out by hand, the CSV, the manual review, the config), the API (keys, refused addresses, limits, the queue, the manual review, what is never written or shown) and end-to-end tests with a real browser against the pages in `samples/`, one of them through the API. The browser tests are skipped on a machine with no Edge or Chrome. One of them scans the generated report with the same engine, with WCAG 2.2 AA and the best practice rules, and requires zero failures.

## Notes

- The scanner drives the browser through the Chrome DevTools Protocol with a small client of its own (`src/A11y.Scanner/Cdp`), instead of a browser automation package. This kept the dependencies to nothing but the axe-core script (see `THIRD-PARTY-NOTICES.md`).
- No license has been chosen for this repository yet.
