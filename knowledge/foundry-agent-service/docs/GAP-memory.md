---
source: https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/what-is-memory
fetched: 2026-12-11
status: RESOLVED
---

# RESOLVED - Agent memory documentation now published

> **Status change (2026-12-11 refresh):** this file recorded a GAP on 2026-05-14 (no Foundry memory doc found at three guessed URLs). Microsoft has since published the pages; the GAP is closed. The concept page is snapshotted in [`memory-concepts.md`](./memory-concepts.md). The file keeps its name so existing references to `GAP-memory.md` keep resolving.

## Where the docs live

| Page | URL | Notes |
|---|---|---|
| Memory in Foundry Agent Service (concept) | https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/what-is-memory | Snapshotted as [`memory-concepts.md`](./memory-concepts.md). Preview. Three memory types (user profile, chat summary, procedural), item-level CRUD, store-level default TTL, direct remember/forget commands. Quotas: 100 scopes/store, 10,000 memories/scope, 1,000 req/min search and update. No VNet integration. |
| Create and use memory (how-to) | https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/memory-usage | Not snapshotted (Python/C#/TypeScript/Java/REST variants, ~70 KB). Read live when implementing. |

Spaarke-specific analysis of these pages (Insights Engine): see [`knowledge/foundry-memory-patterns/README.md`](../../foundry-memory-patterns/README.md).

## Original GAP record (2026-05-14, kept for history)

| URL tried | Result then |
|---|---|
| `https://learn.microsoft.com/en-us/azure/ai-foundry/agents/memory` | 404 |
| `https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/memory` | 404 |
| `https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/tools/memory` | 404 |

The published locations turned out to be `concepts/what-is-memory` and `how-to/memory-usage`.

## Still open

- The `Azure-Samples/ai-foundry-agents-samples` repo (re-checked 2026-12-11, HEAD unchanged) still has no Foundry-managed memory sample; `examples/mem0/` uses the third-party Mem0 library.
- Memory is still **preview**; GA pricing not announced.
