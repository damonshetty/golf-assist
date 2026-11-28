# DirectoryKit.Watch — change watcher (flag-only)

Watches each listing's official fee / visitor page and adds a row to a **manual recheck tracker** (CSV) when the
relevant text changes. It never edits a listing: its only outputs are a state file (hashes + the relevant lines),
the tracker CSV and a run report (JSON + Markdown with every request and the gap before it).

Rules built in (tested in `tests/DirectoryKit.Tests/WatchTests.cs`):

* **Slow**: at least `MinSecondsBetweenRequests` (>= 10, the function refuses less) between ANY two requests, so at
  least 10 s per host too; longer when robots.txt `Crawl-delay` asks. One request at a time (a single semaphore).
  Non-dry runs refuse to start within 6.5 days of the last run unless `--force`.
* **Honest**: User-Agent names the bot and a contact page (`+https://…`), or the function refuses to run.
  GET only, no cookies, redirects not followed (reported so the listing URL can be fixed), 2 MB cap.
* **robots.txt** (RFC 9309): product-token group else `*`; Allow/Disallow with `*` and `$`; longest match, Allow
  wins ties; 4xx = no rules; 5xx / unreachable = disallow. A disallowed page is never fetched and is flagged
  "check by hand".
* **What is hashed**: HTML -> text lines (scripts, styles, head, nav, header, footer, aside, forms dropped; © years
  and cache-busters removed) -> lines holding a money amount or a topic word (profile `topicWords`) -> SHA-256.
  Other page edits (news, menus) don't flag.
* **Dry run** (`--dry-run`): never more than `DryRunMaxSites` (5) hosts, whatever `--max-sites` says.

Host: `src/DirectoryKit.Watch.Worker` (`change-watch`), shaped like an Azure Functions timer trigger
(`ChangeWatchFunction.Run(TimerInfo)`; in Azure: `[TimerTrigger("0 0 6 * * 1")]`) but runs locally, one tick per call.

```
change-watch --targets data/watch/targets-launch92.json --profile data/watch/ukgolfmap.watch-profile.json \
  --state <state.json> --tracker <manual-recheck.csv> --reports <dir> [--dry-run --max-sites 5] [--seed-dir DIR]
```

Targets: `tools/watch/export-watch-targets.php` (golf: `prices_url` as "fees", `source_url` as "visitors").
Before any scheduled use, publish a contact / "about our checker" page and point the User-Agent at it
(today it points at /report-a-change/, the only live contact page).

See `docs/DIRECTORYKIT-CARP-ALIGNMENT.md` for how this lines up with Carp's `Directory.Engine.Freshness`.
