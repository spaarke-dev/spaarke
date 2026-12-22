# Deferred work and found issues (spaarke-rules-engine-r1)

Every entry has a GitHub issue, and every issue has an entry here (project CLAUDE.md §2).

| Date | Issue | Found in | What | Why deferred |
|---|---|---|---|---|
| 2026-12-22 | [#4436](https://github.com/spaarke-dev/spaarke/issues/4436) | 409c adversarial review | A forged Task source link reveals whether an `sprk_event` id exists on the close route: 422 `stamp_mismatch` for an absent row, 403 `source_action_not_writable` for one the caller cannot read. Pre-existing; fails closed; nothing written. | Fixing it means reordering `EngineTaskOrigin` against the caller check in `CloseCoreAsync`, which 405b is also editing; it needs a uac-r2 review of its own. |
