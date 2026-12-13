# Deferred work and found issues — spaarkeai-mcp-bff-api-r3

Each row has a GitHub issue (label `spaarkeai-mcp-bff-api-r3`).

| Date | Issue | What | Where it gets resolved |
|---|---|---|---|
| 2026-12-13 | [#4242](https://github.com/spaarke-dev/spaarke/issues/4242) | MCP route memory under concurrent 48 MiB requests (~250-420 MiB working set per call in-process; no concurrency cap). Not known whether a limit is needed. | Measure at task 039 on DEV; add a limiter only if the numbers call for it (owner 2026-12-13) |
