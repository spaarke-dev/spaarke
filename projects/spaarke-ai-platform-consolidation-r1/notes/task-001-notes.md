# Task 001: docs pair (#3213 + #3665): notes

Done 2026-12-10.

- **#3665** merged as `a9ef4e8f3e` on the owner's approval ("Yes #3665 approved").
- **#3213** was then rebased and merged as `a9c1e681fc`.
  - Conflicts resolved: FAILURE-MODES, CAPABILITY-INDEX (new rows 70 and 71) and the architecture doc's revision table.
  - Added an ADR-039 "Durable hosts" sentence to both twins, linking ADR-052 §7.

**Deviation:** #3665's row in the revision table is relabelled v0.5.2, because #3213 took v0.5.1 first.

**Worktree note:** the #3213 branch was checked out elsewhere, so the merge ran on a local branch, `docs/playbook-architecture-3213-sync`. It was pushed to `docs/playbook-architecture` and the local branch was then deleted.