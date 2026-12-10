# BFF Performance R1

> **Portfolio**: [Project #3918](https://github.com/spaarke-dev/spaarke/issues/3918) · [Board #2](https://github.com/users/spaarke-dev/projects/2) · Epic [#425](https://github.com/spaarke-dev/spaarke/issues/425) · label `bff-performance-r1` — _registered 2026-12-08_

**Quick links:** [plan.md](plan.md) · [tasks/TASK-INDEX.md](tasks/TASK-INDEX.md) · [spec.md](spec.md) · [design.md](design.md) ·
[CLAUDE.md](CLAUDE.md) · evidence: [`docs/assessments/bff-performance-2026-12.md`](../../docs/assessments/bff-performance-2026-12.md)

## Overview

This project makes the Create-record wizards' **Finish** fast enough that a user is not left waiting, and removes the largest
avoidable BFF server load. It works through a fixed list of measured fixes (P1–P9) at existing seams, inside a
**3-week execution timebox**. It is a performance project, not a code-quality program.

## Problem Statement

On dev, the Create Matter Finish (two files plus an email) takes ~54 s: 51 s on the server and ~3 s on the client. The email
send alone takes 19 s, of which ~15 s is post-send work the user does not need to wait for. Indexing each file takes ~4 s,
inline and in series, and every client step runs strictly in series. Separately, a 5-second timeline poll
(`by-regarding`) is the top BFF route, at 208 server-minutes a week on dev.

## Proposed Solution

- Queue the email send's post-send tail in the existing `CommunicationPostSend` job; the thread step stays inline (P1, ruling R1).
- Queue wizard file indexing in the existing app-only `RagIndexing` job, enqueued by the attach endpoint, with one bell to the uploader on final failure (P2, ruling R2).
- Overlap independent client steps in the Finish, keeping result order (P3).
- Back off the timeline poll when idle and pause it under a modal (P4, ruling R3).
- Smaller items: a Document Intelligence polling spike (P5), wider use of existing request caches (P6, P7), a call-count budget guard plus step-timing metrics (P8), and small fixes (P9).

## Scope

**In scope:** P1–P9 as defined in [spec.md](spec.md). This is a closed list; adding an item needs the owner's OK with measured evidence.

**Out of scope:** refactoring for its own sake; new infrastructure (cache services, queues, job types, deployables, packages,
columns); access-model changes (they go to uac-r2); the record-create pipeline itself (field-mapping-server-write-path-r1);
untraced routes; the nightly App Insights p95 alert (a follow-up); enrichment concurrency; production load testing, scaling and SKU changes.

## Stop Rules

- **Timebox:** 3 weeks of execution from the first task. At the timebox, unfinished items are filed as issues, not extended.
- **Exit:** the targets below are met on dev, or every item is done or explicitly dropped with a reason.
- **Diminishing returns:** an item whose measured saving after P1–P3 is < 0.5 s per Finish and < 10 server-min/week is dropped.

## Graduation Criteria

- [ ] Create Matter Finish (two files + email, dev) ≤ 15 s without attachments, measured by an App Insights trace
- [ ] The same Finish with the email attaching both files ≤ 20 s
- [ ] `POST /api/communications/send` ≤ 6 s server time on dev
- [ ] `by-regarding` is no longer the top 7-day route on dev
- [ ] A sent message shows on the record timeline with its thread on the next poll; a final archive or indexing failure produces exactly one bell
- [ ] Call-count budget tests green in CI, with must-fire and must-not-fire controls and a ratchet baseline
- [ ] No regressions: BFF and shared-library test suites green; publish-size delta reported per BFF task
- [ ] uac-r2 review recorded for concurrent create/attach (P3) and the owner-lookup cache (P6)
