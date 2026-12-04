# Copilot tenant constraints (registration rules R1–R8)

> **Last Updated**: 2026-12-04 (register and rules moved; coordination session changed)
> **Last Reviewed**: 2026-11-30
> **Reviewed By**: copilot-platform-coordination (2026-11-30); spaarke-ai-platform-consolidation-r1 owns it from 2026-12-04
> **Status**: Active (binding). Approved by the owner 2026-11-30.
> **Scope**: the **dev** Microsoft 365 Copilot tenant only. These are development-process rules; they do not go into customer tenants or `/provision-environment` (owner, 2026-11-30).
> **Full text, evidence and history**: `projects/spaarke-ai-platform-consolidation-r1/coordination/copilot-registration-rules.md`. Register: `projects/spaarke-ai-platform-consolidation-r1/coordination/tenant-inventory.md`.

Applies to anything a session builds for, or puts into, the dev tenant's Microsoft 365 Copilot: connectors, plugin or app packages, declarative agents, Copilot Studio agents, Cowork skills, Teams Developer Portal OAuth registrations, and Entra apps made only for Copilot.

## The rules

| # | Rule | Enforced by |
|---|---|---|
| R1 | The Spaarke BFF MCP server (`/mcp/{area}`) is registered **once** per tenant, as the federated connector "Spaarke MCP". **R1′:** a declarative agent may have its own private MCP action on the same URL, using the same OAuth registration | Guard `connector` rule (no package `agentConnectors` to a Spaarke MCP URL). The tenant side is the owner's admin-center check |
| R2 | A Spaarke package carries skills, and agents where a practice needs one. It never carries a second connector for an already-registered URL | Guard `connector` rule |
| R3 | Naming: packages "Spaarke …"; skills `^spaarke(-[a-z0-9]+)+$`, ≤ 64 characters; tools `spaarke_{verb}_{object}`; test artifacts have `test`, `probe` or `spike` in the name, product artifacts never do | Guard `name` and `test-name` rules (a package under `projects/` is a test, one under `src/` is product). Tool names: the `mcp-tool-handler` skill and code review (the BFF catalog only checks that a name is unique) |
| R4 | **Register first.** The artifact's row (name, kind, app id, owner project, purpose, install scope, removal plan) is in the register before it is uploaded, created or installed. A removal moves the row to "Removed" with date and who | Guard `register` rule: every committed package's app id is in the register; builders run the guard with `--package` on what they build (below) |
| R5 | A test, spike or probe artifact's row names a removal date or a concrete trigger | Prose and the register review. A removal trigger is free text the repo cannot check |
| R6 | The **owner** makes every admin-center, Entra, Azure portal, Copilot Studio, Power Platform admin and Teams Developer Portal change. Sessions write the steps and ask for a screenshot; they never sign in, enter credentials, click admin actions or handle secrets (root `CLAUDE.md` §9) | Hook `scripts/quality/guard-tenant-admin-browse.py`: opening one of those portals in a browser tool asks the human first |
| R7 | Test artifacts are installed for the owner and the test user only, never All users, unless the test needs it and the row says so | Owner check of the artifact's **Users** tab after upload, recorded in its row. A tenant setting the repo cannot see |
| R8 | Every Spaarke MCP **write** tool is safe to call twice: it checks before it creates, or takes a caller key | BFF `McpToolAuthorization` startup check (a write tool is app-only, never model-callable) plus `DecisionCommitService` / `McpIdempotency` keys; code review for new write tools |

## Before you upload anything

1. Build the package, then run the guard on what you built: `python scripts/quality/check-copilot-packages.py --package <folder-or-zip>` (add `--product` for a production package). It must pass.
2. Send the register row to the spaarke-ai-platform-consolidation-r1 session, which coordinates AI work across projects (or add it on that project's branch) and wait until it is recorded. The row says the install scope (R7) and the removal trigger (R5).
3. Give the owner the upload steps (R6). After upload, ask for the Users-tab screenshot (R7).
4. Report the outcome: installed, refused, or the version that landed. When the artifact is removed, report that too.

## The guard

`scripts/quality/check-copilot-packages.py` scans every tracked `manifest.json` that declares `agentSkills`, `copilotAgents` or `agentConnectors` (Microsoft samples under `knowledge/` and `.claude/archive/` are skipped). It runs in CI (Tier 2, "Check Copilot packages") and is ratcheted by `scripts/quality/copilot-packages.baseline.txt`. Controls: `scripts/quality/tests/test_check_copilot_packages.py`. A placeholder app id (`${{...}}`) is skipped in the scan; the builder that fills it in runs `--package`.

## Known platform behaviour

Gotchas found while testing (catalog update delay, refused app ids after a Cowork upload, per-agent sign-in, Word code runners) are in `projects/spaarke-ai-platform-consolidation-r1/coordination/README.md`.
