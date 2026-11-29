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

## Done on the golf side (29 Nov 2026, local only)

Read-only use of Carp's engine at `/workspace/ec-engine-1128/engine` (`docs/GOLF-REUSE.md`, `config/fieldmaps/carp.json`, `FieldMap.cs`). Nothing in the Carp repo was edited or pushed.

- Field map in Carp's format: `config/fieldmaps/golf.json` (id `post_id`, name `post_title`, official flag `source_official` must be `yes`, sources `source_urls`).
- Route alias: `POST /api/venues/{id}/ask` is the same handler as `POST /api/listings/{id}/ask`.
- Listing-ask eval gate now reports Carp-aligned groups with golf venues: `golden` (22), `injection` (2, question-level on Fulneck), `prompt-leak` (2), plus our existing `redteam` and `control`. Planted-in-page injection stays in the separate red-team gate (`--redteam`).

## Remaining steps to merge into one package

Do these in order. Still do not edit or push everything-carp until Damon approves a shared repo/package.

1. **Target package and TFM.** Pick one name (`Directory.Engine` or `DirectoryKit`) and one TFM (DirectoryKit is net10.0, Directory.Engine is net8.0). Put the shared contracts (Venue/ListingFacts, Ask request/response, Freshness/Watch flag, IFetcher) in that package; keep site-specific hosts (GolfAssist.Api, Carp's API) as thin adapters.
2. **Facts loading.** Add Carp's `FieldMap` loader to this repo (or publish it from the engine) and point it at `config/fieldmaps/golf.json`. Extend `tools/listing-check/export-listings.php` so a flat export includes `source_official` (`yes` when `source_type` is `official_site`), a joined `source_urls` column (`source_url` + `prices_url`), and `course_type` (golf / range / par 3, etc.). Until that lands, keep using `data/listing-facts/launch92.json` (already in the engine's `{id, facts[]}` shape).
3. **Ask service.** Sit `ListingAnswerer` and Carp's Ask service behind one interface with the same contract: one venue, cite every answer, refuse what is not stated, no model required. Keep both `/api/listings/{id}/ask` and `/api/venues/{id}/ask`. Port `ConceptLexicon` golf extensions (`greenfee`, `buggy`, MustCover) from GOLF-REUSE.md when the matcher is shared.
4. **Eval gate.** Keep this listing-ask file release-blocking, with groups `golden`, `injection` and `prompt-leak` always present. Next: add a planted-in-listing-text injection fixture (Carp's `INJ-*` / `test-poison-ignore` pattern) as a golf listing, not only question-level probes. Keep the broader red-team gate (`--redteam`) for planted pages, jailbreak, rate-limit and MCP. Map Carp's `accuracy`→`golden`, `leak`→`prompt-leak`, `madeup`/`refusal`→our NotStated/OutOfScope cases.
5. **Freshness / watch.** One `IFetcher` behind both `PoliteFetcher` implementations (10 s floor, robots, no cookies). One flag list: map `WatchOutcome.Changed`→`SuspectedChange`, `FetchProblem`/`RobotsDisallowed`→`FetchProblem`. Outputs stay flag-only (no writes to a listing). Golf UA/token stays `UKGolfMapChangeWatcher`.
6. **What stays golf-specific.** `DirectoryKit.Trips` and `DirectoryKit.ListingCheck` (and their profiles) are not in the Carp engine; they can consume the shared Venue/facts model later, with a Carp profile for ListingCheck if needed.
7. **Azure stays mock in CI and on the box test API** (`AzureLive=false`, `ChatProvider=None`). A live model is optional behind `IChatClient` and must not be required for Ask.

Until step 1 has Damon's approval, keep changes local to golf-assist; never edit or push the Carp repo.
