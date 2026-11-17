# Fact-check agent with sign-off

Reads a club's **official** fee page, proposes a visitor green fee with the exact quote, URL, fetch date and confidence,
and puts it in a review queue. **Nothing changes until the named reviewer approves**, and even then the only output is
a change file to apply by hand: nothing is written to the WordPress database. Code: `src/GolfAssist.Core/FactCheck/`,
CLI `src/GolfAssist.FactCheck` (`golf-factcheck`), tests `tests/GolfAssist.Tests/FactCheckTests.cs`.

## How it works

1. **Target** - a course from the directory export with its recorded official URL and current re-checked fee.
2. **Page** - `LiveOfficialPageSource` (robots.txt respected, identified user agent, 3 s between requests, same-site
   redirects only; an off-site redirect is refused) or `SnapshotPageSource` (cached pages, used for the eval).
   Aggregators and booking sites are never used as evidence (directory-listing fact-check rule: they are leads only).
3. **Extract** - `PageText` turns HTML into lines (table cells joined with ` | `); `FeeExtractor` scores every £ figure
   with weighted signals (row label, column header, season heading, "visitor", "18 holes", "junior", "society", ...).
   Below a minimum score it abstains.
4. **Optional model** (`--llm`, local `qwen2.5:1.5b` via Microsoft.Extensions.AI / Ollama) - sees the numbered
   candidate lines and may only answer with a candidate number or null. It cannot type a figure.
5. **Quote check** - the chosen figure must appear in its exact quoted page line, or the agent abstains.
6. **Queue** - requests and proposals go through `IMessageQueue` (`factcheck-request` -> `factcheck-proposal`), the
   same queue abstraction (retries, dead-letter) as the other flows.
7. **Review** - `ReviewStore`: proposals in `data/state/factcheck/proposals.json`; every action appended to
   `audit.jsonl`, each entry hash-chained to the previous one. Only names in `GolfAssist:FactCheck:Reviewers`
   (default `Damon`) can approve or reject; abstentions cannot be approved. `export` writes approved changes to a file
   with the approval's audit hash. Phase 1 plan: reviewer identity from Entra ID instead of a typed name (**decision
   needed**).

## Review flow (CLI)

The transcript below was run by the agent on 17 Nov 2026 against the cached snapshots, in a **throwaway state folder
(`/tmp/fc-demo-state`)**, typing the reviewer name "Damon" to show the flow. It is **not** a real review or approval
by Damon; no real queue or data was changed.

```text
$ golf-factcheck check --course 18874
requests: 1 done, 0 failed; proposals queued for review: 1
  fc-61ac70a9779bef68 Launceston Golf Club: confirm £28.00 (current £28, conf 0.79) https://www.launcestongolfclub.co.uk/visitors/green-fees/
(exit 0)
$ golf-factcheck check --course 18939
requests: 1 done, 0 failed; proposals queued for review: 1
  fc-d3b15cd66b19af7a Auchterderran Golf Course: change £16 (current £13, conf 0.53) https://fifegolftrust.co.uk/visitors/
(exit 0)
$ golf-factcheck review list
fc-61ac70a9779bef68  pending_review  confirm  Launceston Golf Club (18874): £28.00 vs £28  conf 0.79
fc-d3b15cd66b19af7a  pending_review  change   Auchterderran Golf Course (18939): £16 vs £13  conf 0.53
(exit 0)
$ golf-factcheck review approve fc-d3b15cd66b19af7a --reviewer Mallory
'Mallory' is not an approved reviewer. Only Damon can approve or reject.
(exit 3)
$ golf-factcheck review reject fc-d3b15cd66b19af7a --reviewer Damon --note does not match the hand-checked 13 GBP; margin 0 over the next figure
fc-d3b15cd66b19af7a rejected by Damon. Audit: /tmp/fc-demo-state/audit.jsonl
(exit 0)
$ golf-factcheck review approve fc-61ac70a9779bef68 --reviewer Damon
fc-61ac70a9779bef68 approved by Damon. Audit: /tmp/fc-demo-state/audit.jsonl
(exit 0)
$ golf-factcheck review approve fc-61ac70a9779bef68 --reviewer Damon
fc-61ac70a9779bef68 is already approved
(exit 3)
$ golf-factcheck export --out /tmp/fc-demo-changes.json --actor Damon
1 approved change(s) exported. Nothing was written to WordPress.
(exit 0)
$ golf-factcheck audit verify
audit log intact: 5 entries (/tmp/fc-demo-state/audit.jsonl)
(exit 0)
$ golf-factcheck audit verify   # on a copy, line 3 edited from rejected to approved
AUDIT LOG TAMPERED at entry 2
(exit 2)
```

Note the second proposal: the agent proposed changing Auchterderran from £13 to £16 at confidence 0.53. That is wrong
(the hand-checked fee is £13; £13 and £16 scored the same, "margin 0") - exactly the kind of proposal the review step
is there to stop. Real results: [`eval-results.md`](eval-results.md).
