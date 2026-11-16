# Architecture

## What exists (the proof of concept)

```
request --> A11y.Api --> A11y.Scanner --> Edge or Chrome (DevTools protocol) + axe-core
                          |              |
                          |              +--> PageScan (raw rules per page)
                          v
                      A11y.Core: ScanAggregator --> ScanResult (findings by rule, WCAG criteria, impact)
                                 Estimator      --> hours and cost from a rate card
                                 ManualReview   --> checklist and findings made by a person
                                 ReportBuilder  --> report.html (accessible) ; CsvExporter --> findings.csv
```

- `A11y.Core` has no browser dependency: everything that matters for the business (grouping, estimating, reporting, manual review) is tested without a browser.
- `A11y.Scanner` is the only part that touches a browser, through a small DevTools protocol client.
- `A11y.Api` is a minimal HTTP API plus the web interface, over the same Core and Scanner. The interface is plain HTML, CSS and JavaScript embedded in the assembly and served from memory with a strict content security policy; it signs in with the API key and keeps a session cookie.
- The API has an API key, strict rules about which addresses may be scanned, and an in-process queue with a worker that runs one scan at a time. Results are files under a data folder and the index of scans is in memory.

```
client --(X-Api-Key)--> A11y.Api --> ScanQueue --> ScanWorker --> A11y.Scanner (browser) --> A11y.Core --> files
```

## What a full service would add

- A database for tenants, domains, scans and findings (today a restart forgets the scan ids), and users instead of one API key.
- Workers in separate containers fed by a durable queue, with screenshots stored as blobs, instead of one in-process worker.
- Findings history per domain, to show regressions between scans.
- A web application: register a domain, define flows, see results and reports.
- A manual review module with the screen reader checklist, evidence and recordings stored with the findings.
- Export to Azure DevOps and Jira through their APIs (the proof of concept writes a CSV so that no credential is needed).
- Scheduled monitoring, and a channel for reports from assistive technology users.

## Decisions to take before building more

- Whether the product is the automatic scan, the manual review, or the combination (the proof of concept assumes the combination).
- Where the estimate numbers come from (the rate card defaults are placeholders until they are calibrated with real hours).
- Scanning pages behind a login means holding the customer's credentials. The proof of concept supports it only through environment variables.
