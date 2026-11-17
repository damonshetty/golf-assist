# Rollback procedure (exercised 17 Nov 2026)

Local / Phase 0. A release is a published build of one git ref in `.release/<ref>/` (`tools/ops/release.sh <ref>`,
built from a clean worktree, commit recorded in `COMMIT`); `.release/current` points at the live one.
Same data file and flags file across releases, so a rollback changes code only.

## Procedure

1. Decide: roll back if a release caused the problem and the faster levers (model flag, kill switch; see `runbook.md`)
   don't fix it.
2. Make sure the target is built: `ls .release/<tag>/GolfAssist.Api.dll`. If not, `tools/ops/release.sh <tag>` (took
   25.7 s for `v0.1.0`; do it **before** you need it - keep the previous release built).
3. `tools/ops/rollback.sh <tag>` - stops the process, re-points `current`, starts, waits for `/healthz`, smoke-tests
   `/api/ask` (expects `£28` for Launceston). Prints UTC timestamps for each step.
4. Check `/healthz` (`service_version`, `courses`, `indexed`) and `/ops/slo?minutes=5` (if the target has the ops pack).
5. Roll forward the same way once fixed: `tools/ops/rollback.sh <new ref>`.

Phase 1 (not set up): Container Apps keeps revisions; rollback is a traffic shift
(`az containerapp ingress traffic set --revision-weight <old>=100`) with no cold start of the old revision if it is
kept warm.

## Exercise, 17 Nov 2026 (full 2,287-course data)

Log: `ops/rollback/rollback-2026-11-17.log`. Times UTC.

| Step | Back to `v0.1.0` (a243e2b) | Forward to `b1be99a` |
|---|---|---|
| Requested | 00:42:31.494 | 00:42:32.922 |
| Old process stopped | 00:42:31.621 | 00:42:33.052 |
| Healthy | 00:42:32.637 | 00:42:34.372 |
| Smoke test passed (`£28`) | 00:42:32.808 | 00:42:34.476 |
| **Request to verified** | **1.31 s** | **1.55 s** |
| Not serving (stop to healthy) | 1.02 s | 1.32 s |

## Findings

1. **About 1-1.3 s of downtime per switch.** One local process, so requests in that gap get connection refused.
   Acceptable for Phase 0; Phase 1 revision traffic shifting avoids it.
2. **Rolling back across interface revisions breaks consumers.** `v0.1.0` predates the eval interface: its
   `/api/ask` returns only `answer_id` and `response`, and `/healthz` has no `interface_version`. A rollback to it would
   break the Carp Directory suite and the ops endpoints. Rule added: roll back only to a release with the same
   `interface_version`; check `/healthz` → `interface_version` after any rollback; clients should check it too.
3. Building a release takes ~26 s; keep the previous one built so rollback doesn't wait for a build.
