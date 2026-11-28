# DirectoryKit (golf-assist) vs Carp's Directory.Engine (everything-carp/engine, draft PR #5)

Read-only comparison (Carp code read on GitHub at e6111bd; nothing in the Carp repo was changed). Both are
site-neutral .NET engines; DirectoryKit targets net10.0, Directory.Engine net8.0. To merge later, keep the
public shapes below aligned and move one implementation behind the other's interface.

| Concern | DirectoryKit (here) | Directory.Engine (Carp) | Merge note |
|---|---|---|---|
| Listing facts | `DirectoryKit.Answers.ListingFacts` (key, label, value, source_url, checked_on) from a site exporter | `Venue` + `facts` via field-map JSON (`config/fieldmaps/*.json`, official flag) | A field map can emit our facts file; or add a `FieldMap` loader that produces `ListingFacts`. |
| Ask about this venue | `ListingAnswerer` (facts / rules modes, optional `IChatClient` behind `FactGuard`), `POST /api/listings/{id}/ask` | Ask service, `ConceptLexicon`, `POST /api/venues/{id}/ask`, Deterministic chat client | Same contract (scoped to one venue, cite every answer, refuse what isn't stated). Route names differ: alias one to the other. Eval sets: both keep golden + injection + prompt-leak groups release-blocking. |
| Change / freshness | `DirectoryKit.Watch`: hash of relevant text lines per page -> `TrackerCsv` rows (`to recheck`) | `Directory.Engine.Freshness`: compares stored facts with page text (`FactComparer`) -> `FreshnessFlag` (SuspectedChange, NotFoundOnPage, ClosureNotice, FetchProblem) + report | Complementary: ours says "this page's fee lines changed"; theirs says "this stored fact may be wrong". Merge as two detectors feeding one flag list; map `WatchOutcome.Changed`→`SuspectedChange`, `FetchProblem`→`FetchProblem`, `RobotsDisallowed`→`FetchProblem` (detail "robots"). |
| Politeness | `PoliteFetcher`: >= 10 s between any requests, one at a time, crawl-delay honoured upward, no cookies/redirects, size cap | `PoliteFetcher` + `HostRateLimiter` (10 s floor per host), `ResponseCache`, `MinDaysBetweenRuns` 6.5 | Same rules. Theirs caches responses; ours keeps only hashes + relevant lines. Either fetcher can sit behind one `IFetcher`. |
| robots.txt | `RobotsTxt` (own RFC 9309 matcher, no deps) | `RobotsPolicy` (TurnerSoftware.RobotsExclusionTools), same status rules (4xx allow, 5xx/unreachable disallow) | Identical verdict enum and status semantics, so tests can be shared. |
| Identity | profile `productToken` + `userAgent` (`UKGolfMapChangeWatcher/0.1 (+https://ukgolfmap.co.uk/report-a-change/; …)`) | `FreshnessOptions.ProductToken` / `UserAgent` (`EverythingCarpFreshnessBot/1.0 (+…/contact/)`) | Same idea; one options record would do. |
| Output | tracker CSV + JSON/MD report (flag-only) | JSON/MD report (flag-only, "a person must check each flag") | Same policy: nothing writes to a listing. |
| Trip planner | `DirectoryKit.Trips` (why listed; ranks only hand-checked fees) | — | Golf-only for now; profile words make it reusable. |
| Listing data checker | `DirectoryKit.ListingCheck` (+ CLI, workflow) | — | Could run on Carp exports with a Carp profile. |

Not done (by rule): no edits, branches or pushes to everything-carp; no Carp files touched.
