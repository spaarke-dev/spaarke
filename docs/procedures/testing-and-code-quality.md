# Testing and Code Quality Procedures

> **Purpose**: Authoritative guide for the Spaarke code quality system, covering the full quality lifecycle: pre-commit hooks, PR quality gates, nightly sweeps, weekly summaries, quarterly audits, and task-level quality gates within Claude Code.
>
> **Last Updated**: 2026-06-01 (r2 task 080 — added BFF test suite repair lessons + TestClock pattern)
> **Last Reviewed**: 2026-10-14
> **Reviewed By**: `ci-cd-unit-test-remediation-r1` task 077 (2026-10-14 — PR gates rewritten for the CI Router after `sdap-ci.yml` was retired); `sdap.bff.api-test-suite-repair-r2` Phase 5 task 080 (codifies FR-07, FR-13, FR-09 + Track E lessons); `customer-provisioning-orchestration-r1` (2026-09-30 doc-drift fix — Nightly Quality / Weekly Quality / Claude Code Action sections corrected after `nightly-quality.yml`, `weekly-quality.yml`, and `claude-code-review.yml` were deleted)
> **Status**: Current

---

## Overview

This guide explains the complete code quality system in the Spaarke development workflow. Quality assurance operates at **five levels**, from individual developer commits through quarterly audits.

**Quality Lifecycle Layers**:

| Layer | When | Tools | Blocking? |
|-------|------|-------|-----------|
| **Pre-commit** | Every `git commit` | Husky + lint-staged (Prettier, ESLint, dotnet format) | Yes |
| **Task-level** | During Claude Code task execution | code-review, adr-check, lint (Step 9.5) | Yes |
| **PR gates** | Every pull request (`CI / Router` + `Client lint`, required; `CI Standalone Checks`, advisory) | Compile, ArchTests, eval/tenant/Compose gates, format of changed C# files (Tier 1, blocking); whole-solution format, lint (Tier 2, advisory); full unit tests (Tier 2; a new, repeated failure fails `Router`); dependency audit, Release build, Compose client gate, client typecheck, PCF ESLint (standalone, advisory) | Router + Client lint: Yes |
| **Hourly on master** | Minute 23, on the newest commit; by hand on any master commit | Full unit tests (`ci-master-full-tests.yml`); they do not run after every merge | Needed for a deploy: the commit status `master-full-unit-tests` ([details](ci-cd-workflow.md#ci-master-full-testsyml--master-full-tests)) |
| **Nightly** | Daily 09:40 UTC | Full test suite, SonarCloud, Claude AI review, dependency audit | Advisory |
| **Weekly** | Fridays 10 PM UTC | Trend aggregation from nightly runs | Advisory |
| **Quarterly** | Manual trigger | Full audit runbook | Advisory |

**Key Concepts**:
- Pre-commit hooks catch formatting and lint issues **before code enters git**
- Task-level quality gates run **automatically** after code implementation (Step 9.5)
- PR gates enforce build, test, and quality checks on **every pull request**
- Nightly sweeps provide deep analysis that would be too slow for PR-time
- Weekly summaries track quality trends over time
- UI testing runs **with user confirmation** for PCF/frontend tasks (Step 9.7)
- Repository cleanup runs at **project completion** (Task 090)
- Human-in-loop at **decision points**, not execution

---

## Table of Contents

1. [Pre-Commit Hooks (Husky + lint-staged)](#pre-commit-hooks-husky--lint-staged)
2. [Task-Level Quality Gates (Step 9.5)](#task-level-quality-gates-step-95)
3. [Code Review (Step 9.5)](#code-review-step-95)
4. [ADR Compliance Check (Step 9.5)](#adr-compliance-check-step-95)
5. [Linting (Step 9.5)](#linting-step-95)
6. [PR Quality Gates (CI Router)](#pr-quality-gates-ci-router)
7. [Nightly Quality Pipeline](#nightly-quality-pipeline)
8. [Weekly Quality Summary](#weekly-quality-summary)
9. [Quarterly Audit](#quarterly-audit)
10. [UI Testing (Step 9.7)](#ui-testing-step-97)
11. [Claude Code Hooks](#claude-code-hooks)
12. [Agent Code-Navigation Tools](#agent-code-navigation-tools)
13. [AI-Assisted PR Reviews](#ai-assisted-pr-reviews)
14. [Repository Cleanup (Task 090)](#repository-cleanup-task-090)
15. [Module-Specific Test Guidance](#module-specific-test-guidance)
16. [Test Selection Matrix](#test-selection-matrix)
17. [Coverage Targets](#coverage-targets)
18. [Architecture Test Enforcement](#architecture-test-enforcement)
19. [BFF Test Suite Repair Lessons (2026-06-01 — r2 codification)](#bff-test-suite-repair-lessons-2026-06-01--r2-codification)
    - [Asymmetric-Registration Pre-Commit Check](#asymmetric-registration-pre-commit-check-lesson-1)
    - [Fixture-Config-FIRST Inspection Protocol](#fixture-config-first-inspection-protocol-lesson-2)
    - [Empirical-Reproduction-FIRST Protocol](#empirical-reproduction-first-protocol-lesson-3)
    - [Deterministic Test Data: TestClock + IGuidProvider Pattern](#deterministic-test-data-testclock--iguidprovider-pattern-fr-13)
20. [Complete Quality Flow](#complete-quality-flow)
21. [Skill Reference](#skill-reference)

---

## Pre-Commit Hooks (Husky + lint-staged)

Pre-commit hooks are the first quality layer, catching formatting and lint issues before code enters git history.

### Configuration

| Component | Config File | Purpose |
|-----------|------------|---------|
| Husky | `.husky/pre-commit` | Runs `npx lint-staged` on every commit |
| lint-staged | `.lintstagedrc.mjs` | Defines per-filetype commands for staged files |
| Prettier | `.prettierrc.json` | TypeScript/JSON/YAML formatting rules |
| ESLint | `src/client/pcf/eslint.config.mjs` (+ per-control configs) | TypeScript/React linting rules |
| dotnet format | `.editorconfig` | C# formatting rules |

### What Runs on Commit

| File Type | Tool | Action |
|-----------|------|--------|
| `*.ts`, `*.tsx` | Prettier + ESLint | Format, then lint (from nearest eslint.config directory) |
| `*.json`, `*.yaml`, `*.yml` | Prettier | Format |
| `*.cs` | `dotnet format whitespace --folder` | Whitespace-format the staged files (~2 s; no MSBuild workspace). A commit that skips the hook (`--no-verify`) is caught by Tier 1 `Format (changed C# files)` |

### Performance Target

Pre-commit hooks MUST complete in **< 10 seconds** (lint-staged runs only on staged files, not the full codebase).

### Reproducing the Tier 2 Prettier check locally

The Tier 2 advisory `Lint (ESLint + Prettier)` job runs exactly this from the repo root:

```bash
npx prettier --check "src/client/**/*.{ts,tsx}" --no-error-on-unmatched-pattern
```

Run that verbatim and you will see the same result CI sees. To list only the offending
files, swap `--check` for `--list-different`.

#### Why this used to be irreproducible (fixed 2026-08-28, task CICD-092 / issue #849's sibling #850)

`.prettierrc.json` set **`"endOfLine": "crlf"`**, which nothing else in the repo backed —
`.editorconfig` scopes `end_of_line = crlf` to `[*.{cs,csx,vb,vbx}]` only, and `.gitattributes`
has `text eol=crlf` rules only for those same C# types. TypeScript had **no declared
line-ending policy at all**.

The result was a check that could only ever pass on one platform:

| | Working tree | Prettier expected | Result |
|---|---|---|---|
| Windows dev (`core.autocrlf=true`) | CRLF | CRLF | ✅ 0 files |
| Linux CI (stored bytes) | LF | CRLF | ❌ **1,907 of 1,911 files** |

So CI was flagging essentially every TypeScript file in `src/client/`, for line endings alone,
while the same command on a developer machine reported a clean tree. A check nobody can
reproduce is a check nobody can fix, and therefore one people learn to ignore.

**The fix was `"endOfLine": "auto"`**, which accepts whatever line ending a file already has.
Line endings are then governed where they belong — by Git (`core.autocrlf` + `.gitattributes`) —
rather than being asserted independently by the formatter for a file type the repo never
declared a policy for. Verified at 0 differences against both a CRLF working tree and a
simulated LF checkout.

> **Do not "fix" this back to `crlf` or `lf`.** Either value re-breaks one of the two platforms.
> If TypeScript ever needs a real line-ending policy, declare it in `.editorconfig` **and**
> back it with a matching `.gitattributes` `text eol=` rule — the pattern already used for
> `*.cs` — and only then tighten Prettier to match.

### Skipping Hooks (Emergency Only)

```bash
# Skip pre-commit hooks (use sparingly — CI will catch issues)
git commit --no-verify -m "fix(api): emergency hotfix — skipping hooks, justification: [reason]"
```

Hooks are automatically skipped in CI environments (`$CI=true`).

**Important**: When skipping hooks, document the justification in the commit message. CI will still enforce the same checks -- skipping hooks only defers the feedback.

### Updating Hooks

If you modify `.lintstagedrc.mjs` or add a new ESLint config directory, test the hooks locally:

```bash
# Verify Husky is installed
npx husky --version

# Re-install hooks after cloning or after package.json changes
npx husky install

# Test lint-staged without committing
npx lint-staged --verbose
```

### Husky Troubleshooting

| Issue | Cause | Fix |
|-------|-------|-----|
| "command not found: npx" | Node.js not in PATH when hook runs | Ensure Node.js is installed and in system PATH; on Windows, restart terminal after Node install |
| Hook not firing on commit | Husky not initialized or `.husky/pre-commit` missing | Run `npx husky install` to re-initialize; verify `.husky/pre-commit` exists and contains `npx lint-staged` |
| "permission denied" on `.husky/pre-commit` (macOS/Linux) | Hook file not executable | Run `chmod +x .husky/pre-commit` |
| lint-staged hangs or times out | ESLint running on too many files or missing node_modules | Run `npm ci` in the relevant directory; check `.lintstagedrc.mjs` for correct glob patterns |
| "Cannot find module" errors from lint-staged | Dependencies not installed | Run `npm ci` at repo root and `npm ci` in `src/client/pcf/` |
| Hook runs but doesn't catch formatting | Files not staged (only staged files are checked) | Stage files with `git add` before committing; lint-staged only processes staged files |

---

## Task-Level Quality Gates (Step 9.5)

Quality gates are checkpoints that run during Claude Code task execution to ensure code meets standards before completion.

### When Quality Gates Run

```
task-execute workflow:
  │
  ├─ Steps 1-8: Implementation
  │     └─→ Write code, build, test
  │
  ├─ Step 9: Verify Acceptance Criteria
  │     └─→ Check task requirements met
  │
  ├─ Step 9.5: Quality Gates (AUTOMATED)  ← 🔒 Mandatory
  │     ├─→ code-review
  │     ├─→ adr-check
  │     └─→ lint
  │
  ├─ Step 9.7: UI Testing (PROMPTED)      ← 👤 User confirms
  │     └─→ ui-test (if PCF/frontend)
  │
  └─ Step 10: Task Complete
```

### Quality Gate Types

| Gate | When | Blocking | Automation |
|------|------|----------|------------|
| **Code Review** | After implementation | Critical issues block | Fully automated |
| **ADR Check** | After implementation | Violations block | Fully automated |
| **Linting** | After implementation | Errors block | Fully automated |
| **UI Testing** | After deployment | Issues reported | User confirms start |
| **Repo Cleanup** | Project end | None (informational) | User approves deletions |

---

## Automated vs Human-in-Loop

### What's Fully Automated

| Operation | Skill | Human Action |
|-----------|-------|--------------|
| Code review execution | code-review | None - runs automatically |
| ADR validation | adr-check | None - runs automatically |
| Lint execution | npm/dotnet | None - runs automatically |
| Issue detection | All | None - issues reported |
| Fix suggestions | code-review | None - suggestions provided |

### What Requires Human Decision

| Checkpoint | Skill | Human Decides |
|------------|-------|---------------|
| Fix warnings now vs later | code-review | "Fix warnings now or proceed?" |
| Start UI testing | ui-test | "Run browser-based testing? [Y/n]" |
| Login/CAPTCHA | ui-test | Manual authentication |
| Approve file deletions | repo-cleanup | Review report, approve removals |
| Skip quality gate | All | Must document reason |

### Decision Points in task-execute

```
Step 9.5: Quality Gates
  │
  ├─ Code Review runs automatically
  │     │
  │     ├─ IF critical issues: MUST fix (no choice)
  │     │
  │     └─ IF warnings only:
  │           👤 USER DECIDES: "Fix warnings now or proceed?"
  │
  ├─ ADR Check runs automatically
  │     │
  │     └─ IF violations: MUST fix (no choice)
  │
  └─ Lint runs automatically
        │
        └─ IF errors: MUST fix (no choice)

Step 9.7: UI Testing (PCF/frontend tasks)
  │
  👤 USER DECIDES: "Run browser-based testing? [Y/n]"
  │
  ├─ IF yes:
  │     ├─ Claude navigates browser automatically
  │     ├─ 👤 USER: Login if prompted
  │     └─ Claude executes tests automatically
  │
  └─ IF no:
        └─ Reason documented, continue to Step 10
```

---

## Code Review (Step 9.5)

### What It Checks

The code-review skill performs multi-dimensional analysis:

| Category | Checks | Severity |
|----------|--------|----------|
| **Security** | Hardcoded secrets, SQL injection, XSS, auth gaps | Critical |
| **Performance** | N+1 queries, blocking calls, missing async | Warning |
| **Style** | Naming conventions, method length, complexity | Suggestion |
| **ADR Compliance** | Architecture patterns (delegated to adr-check) | Critical |

### How It Works

```
1. GET files modified in this task
   → From current-task.md "Files Modified" section

2. CATEGORIZE files by type
   → .cs → .NET review checklist
   → .ts/.tsx → TypeScript/PCF review checklist
   → Dataverse write-path code → ADR-002 WP-1…WP-8 (no plugins; invariants server-side)

3. RUN security checks
   → Secrets detection
   → Input validation
   → Authorization patterns

4. RUN performance checks
   → Async patterns
   → Query patterns
   → Resource management

5. RUN style checks
   → Naming conventions
   → Code organization
   → Documentation

6. GENERATE report
   → Critical (must fix)
   → Warnings (should fix)
   → Suggestions (optional)
```

### Example Output

```markdown
## Code Review Report

**Files Reviewed:** 5 files
**Review Depth:** standard

### 🔴 Critical Issues (Block Merge)

1. **Hardcoded connection string** in `src/server/api/Services/DataService.cs:45`
   - Issue: Connection string contains credentials
   - Fix: Move to configuration/Key Vault

### 🟡 Warnings (Should Address)

1. **Missing null check** in `src/client/pcf/Panel/index.ts:78`
   - Issue: `data.items` accessed without null check
   - Fix: Add optional chaining `data?.items`

### 🔵 Suggestions (Consider)

1. Method `ProcessData` is 65 lines - consider splitting

### Recommended Actions

1. [Critical] Move connection string to appsettings.json
2. [Warning] Add null check for data.items
```

### Invoking Manually

```bash
# Review all uncommitted changes
/code-review

# Review specific files
/code-review src/server/api/

# Review with focus area
"Do a security review of the auth endpoints"
```

---

## ADR Compliance Check (Step 9.5)

### What It Checks

The adr-check skill validates code against Architecture Decision Records:

| ADR | Constraint | Violation Example |
|-----|------------|-------------------|
| ADR-001 | BFF endpoints in Minimal API; no Functions or Durable Task packages inside the BFF (placement of background work: ADR-052) | Using `[Function]` / `[FunctionName]` attribute in `Sprk.Bff.Api` |
| ADR-002 | No Dataverse plugins; record invariants owned server-side (WP-1…WP-8) | Any `IPlugin` type; invariant enforced only in a wizard `onFinish` |
| ADR-006 | PCF over webresources | Creating legacy .js webresource |
| ADR-007 | Graph types isolated | GraphServiceClient in controller |
| ADR-008 | Endpoint filters for auth | Global middleware for auth |
| ADR-021 | Fluent UI v9, no hard-coded colors | Using `#ffffff` instead of tokens |

### How It Works

```
1. IDENTIFY resource types in modified files
   → API endpoint → ADR-001, ADR-008, ADR-010
   → PCF control → ADR-006, ADR-011, ADR-012, ADR-021
   → Dataverse write path / record create → ADR-002
   → Caching → ADR-009

2. LOAD applicable ADRs
   → .claude/adr/ADR-XXX-*.md (concise versions)

3. CHECK each constraint
   → Pattern matching
   → Code analysis

4. REPORT violations
   → Violation description
   → ADR reference
   → Fix guidance
```

### Example Output

```markdown
## ADR Compliance Report

### 🔴 Violations Found

**ADR-002: No Dataverse Plugins / Server-Side Write Path**
- File: `src/client/shared/Spaarke.UI.Components/src/components/CreateEventWizard/eventService.ts` *(illustrative)*
- Violation: record invariant (creation-time field mapping, formerly done by the client engine deleted in task 035) enforced only in client wizard code
- Constraint: "Client code MAY preview an invariant but MUST NOT be its only enforcement" (WP-2)
- Fix: Apply the invariant in the BFF write path (single server owner, WP-1) and create via a BFF endpoint (WP-3)

**ADR-021: Fluent UI v9 Design System**
- File: `src/client/pcf/Panel/styles.ts:12`
- Violation: Hard-coded color `#ffffff`
- Constraint: "Use semantic tokens, no hard-coded colors"
- Fix: Replace with `tokens.colorNeutralBackground1`

### ✅ Compliant Areas

- ADR-001: Minimal API patterns ✓
- ADR-008: Endpoint filter usage ✓
```

### Invoking Manually

```bash
# Check all changes
/adr-check

# Check specific path
/adr-check src/client/pcf/
```

---

## Linting (Step 9.5)

### Prettier (TypeScript/JSON/YAML Formatting)

**What it does**: Enforces consistent code formatting for TypeScript, JSON, and YAML files across the repository.

**When it runs**: Pre-commit (via Husky/lint-staged), PR (Tier 2 `lint` job in `ci-tier2-advisory.yml`, advisory), Step 9.5 quality gates.

**Configuration**: `.prettierrc.json` at repository root:
```json
{
  "printWidth": 120,
  "tabWidth": 2,
  "useTabs": false,
  "semi": true,
  "singleQuote": true,
  "trailingComma": "es5",
  "bracketSpacing": true,
  "arrowParens": "avoid",
  "endOfLine": "crlf"
}
```

**Run Locally**:
```bash
# Check formatting (reports violations without modifying files)
npx prettier --check "src/client/**/*.{ts,tsx}"

# Auto-fix formatting
npx prettier --write "src/client/**/*.{ts,tsx}"

# Check all supported file types
npx prettier --check "src/client/**/*.{ts,tsx,json,yaml,yml}"
```

**How to interpret results**: Prettier outputs a list of files that do not match the expected format. If the command exits with code 1, formatting violations exist.

**Troubleshooting**:

| Issue | Cause | Fix |
|-------|-------|-----|
| "No parser could be inferred" error | File extension not recognized by Prettier | Check `.prettierrc.json` and ensure the file type is supported; add `--parser typescript` if needed |
| Prettier conflicts with ESLint | Prettier and ESLint disagree on formatting | Prettier runs first (formatting), then ESLint (logic). lint-staged handles this order automatically |
| CRLF/LF mismatch | `endOfLine` setting doesn't match git config | Ensure `.prettierrc.json` has `"endOfLine": "crlf"` (Windows) and git `autocrlf` is set appropriately |

### ESLint (TypeScript/React Linting)

**What it does**: Enforces TypeScript/React coding standards, catches type issues, and validates Power Apps component framework rules.

**When it runs**: Pre-commit (via Husky/lint-staged), PR (client-quality job with `--max-warnings 0`), Step 9.5 quality gates.

**Configuration**: `src/client/pcf/eslint.config.mjs` (flat config format). Key rule sets:
- `@eslint/js` recommended
- `typescript-eslint` recommended + stylistic
- `eslint-plugin-promise` flat/recommended
- `@microsoft/eslint-plugin-power-apps` paCheckerHosted

Per-control overrides exist in `src/client/pcf/{ControlName}/eslint.config.mjs` for controls with specific needs.

**Strictened rules** (added in this project):
- `@typescript-eslint/no-explicit-any`: warn
- `@typescript-eslint/no-empty-function`: warn
- `@typescript-eslint/array-type`: warn
- `@typescript-eslint/consistent-generic-constructors`: warn
- `@typescript-eslint/consistent-indexed-object-style`: warn
- `promise/always-return`: warn
- `promise/catch-or-return`: warn

**Run Locally**:
```bash
# Run ESLint strict check (same as CI)
cd src/client/pcf && npx eslint . --max-warnings 0

# Auto-fix available issues
cd src/client/pcf && npx eslint . --fix

# Check a specific control
cd src/client/pcf && npx eslint UniversalDatasetGrid/ --max-warnings 0
```

**How to interpret results**: ESLint outputs violations grouped by file. Each violation shows the rule name, severity (error/warning), line number, and message. With `--max-warnings 0`, any warning causes a non-zero exit code.

**Justified suppressions**: When a rule violation is intentional and correct, suppress it inline with a comment explaining why:
```typescript
// eslint-disable-next-line @typescript-eslint/no-explicit-any -- Dataverse SDK returns untyped data
const rawData: any = context.parameters.dataset;
```

**Troubleshooting**:

| Issue | Cause | Fix |
|-------|-------|-----|
| "Cannot find module 'eslint-plugin-promise'" | ESLint dependencies not installed in pcf directory | Run `cd src/client/pcf && npm ci` |
| Flat config not loading | ESLint < 9 or wrong config file name | Ensure ESLint 9+ and file is named `eslint.config.mjs` |
| PA Checker rules producing false positives | Power Apps rules don't apply to all controls | Rules are set to `"off"` in base config; enable per-control if needed |

### C# Formatting and Linting (Roslyn Analyzers + dotnet format)

**What it does**: Enforces C# code formatting via EditorConfig rules and catches code quality issues via Roslyn analyzers.

**When it runs**: Pre-commit (via Husky/lint-staged for staged .cs files), PR (code-quality job), Step 9.5 quality gates.

**Configuration**: `.editorconfig` (formatting rules), `Directory.Build.props` (TreatWarningsAsErrors).

**Run Locally**:
```bash
# Check formatting without modifying files (same as CI)
dotnet format --verify-no-changes --verbosity diagnostic

# Auto-fix formatting
dotnet format

# Build with warnings as errors (catches Roslyn analyzer issues)
dotnet build --warnaserror
```

**Troubleshooting**:

| Issue | Cause | Fix |
|-------|-------|-----|
| "dotnet format" changes files unexpectedly | `.editorconfig` rules differ from IDE settings | Run `dotnet format` and commit the changes; ensure `.editorconfig` is authoritative |
| Build fails with CS8600 (nullable reference) | Nullable reference type analysis | Add null checks or use `!` operator with comment if safe |

### PSScriptAnalyzer (PowerShell Linting)

**What it does**: Analyzes PowerShell scripts for security issues, best practice violations, and code quality problems.

**When it runs**: Nightly quality pipeline (ai-code-review job indirectly reviews scripts). Can be run locally on demand.

**Configuration**: `PSScriptAnalyzerSettings.psd1` at repository root. Key rule categories:
- **Error severity** (security): `PSAvoidUsingPlainTextForPassword`, `PSAvoidUsingInvokeExpression`, credential-related rules
- **Warning severity** (best practice): `PSUseDeclaredVarsMoreThanAssignments`, `PSAvoidGlobalVars`, `PSAvoidUsingEmptyCatchBlock`, `PSAvoidUsingCmdletAliases`
- **Excluded**: `PSAvoidUsingWriteHost` (intentional in deployment scripts)

**Run Locally**:
```powershell
# Install PSScriptAnalyzer (if not already installed)
Install-Module -Name PSScriptAnalyzer -Scope CurrentUser -Force

# Analyze all scripts with project settings
Invoke-ScriptAnalyzer -Path scripts/ -Settings PSScriptAnalyzerSettings.psd1 -Recurse

# Analyze a specific script
Invoke-ScriptAnalyzer -Path scripts/Deploy-BffApi.ps1 -Settings PSScriptAnalyzerSettings.psd1

# Show only errors (security issues)
Invoke-ScriptAnalyzer -Path scripts/ -Settings PSScriptAnalyzerSettings.psd1 -Recurse -Severity Error
```

**How to interpret results**: Each finding shows the rule name, severity (Error/Warning/Information), file, line, and message. Error-severity findings (security issues) should be fixed immediately. Warning-severity findings should be addressed during remediation.

**Troubleshooting**:

| Issue | Cause | Fix |
|-------|-------|-----|
| "PSScriptAnalyzer module not found" | Module not installed | Run `Install-Module -Name PSScriptAnalyzer -Scope CurrentUser` |
| False positive on `Write-Host` | Rule not excluded | Verify `PSAvoidUsingWriteHost` is in `ExcludeRules` in `PSScriptAnalyzerSettings.psd1` |
| Too many warnings on legacy scripts | Scripts written before standards were established | Fix incrementally; focus on Error-severity findings first |

### SonarCloud (Deep Static Analysis)

**What it does**: Provides deep static analysis including code smells, bugs, vulnerabilities, security hotspots, and code coverage tracking. Includes AI Code Assurance for LLM-generated code detection.

**When it runs**: Nightly quality pipeline (sonarcloud-analysis job, depends on test-and-coverage for coverage data).

**Configuration**: `sonar-project.properties` at repository root. Key settings:
- **Project**: `spaarke-dev_spaarke` (organization: `spaarke-dev`)
- **Sources**: `src/` (excludes `src/solutions/`, `node_modules/`, `dist/`, `bin/`, `obj/`)
- **Coverage**: Reads OpenCover reports from `**/coverage.opencover.xml`
- **Duplicate detection**: Excludes test files

**Dashboard**: Access at `https://sonarcloud.io/project/overview?id=spaarke-dev_spaarke`

**Quality Gate Conditions** (default SonarCloud gate):
- New code coverage >= 80% (or project-configured threshold)
- No new bugs with severity > minor
- No new vulnerabilities
- No new security hotspots (reviewed)
- Code smells on new code within threshold

**Run Locally** (requires SonarCloud token):
```bash
# Install SonarScanner (if not already installed)
dotnet tool install --global dotnet-sonarscanner

# Begin analysis
dotnet sonarscanner begin /k:"spaarke-dev_spaarke" /o:"spaarke-dev" /d:sonar.token="$SONAR_TOKEN" /d:sonar.host.url="https://sonarcloud.io"

# Build
dotnet build

# End analysis (uploads to SonarCloud)
dotnet sonarscanner end /d:sonar.token="$SONAR_TOKEN"
```

**How to interpret results**: Visit the SonarCloud dashboard. The "Overall Code" tab shows cumulative metrics. The "New Code" tab shows metrics for code changed since the last analysis period. Focus on "New Code" metrics -- these reflect the quality of recent changes.

**Troubleshooting**:

| Issue | Cause | Fix |
|-------|-------|-----|
| "Coverage not updating" on dashboard | Coverage reports not uploaded or wrong path | Check `sonar.cs.opencover.reportsPaths` in `sonar-project.properties`; verify Coverlet generates OpenCover format |
| Quality gate stuck on "Computing" | Analysis still processing | Wait 2-3 minutes; SonarCloud processes asynchronously |
| "Project not found" error | Wrong project key or missing SONAR_TOKEN | Verify `sonar.projectKey` matches SonarCloud project; ensure `SONAR_TOKEN` secret is set in GitHub |
| Local scan fails with authentication error | Token expired or incorrect | Generate a new token at `https://sonarcloud.io/account/security` |

---

## Client type-aware lint ratchet (`client-lint`)

One shared, **type-aware** ESLint 9 toolchain lints the client packages against each package's own tsconfig and blocks only **new** violations. It lives in `scripts/quality/client-lint/` (own `package.json`; packages do not get their own ESLint setups).

- **Rule (P2):** `@typescript-eslint/no-unnecessary-condition` at `error`, on non-test `src/**`. It flags a dead `if (!res.ok)` / `res.status === 404` after `AuthenticatedFetchFn` (which resolves to `OkResponse`: `ok: true`, 2xx). Nothing else is enabled; existing rules are untouched.
- **Covered:** Spaarke.UI.Components, AI.Widgets, Compose.Components, Communication.Components, DailyBriefing.Components, `src/solutions/{SpaarkeAi,LegalWorkspace,Reporting}`, the five eBilling code pages `src/solutions/{InvoiceFiles,InvoiceReview,CreateInvoiceWizard,RuleReview,RecordProcedures}` (their `npm run lint` runs `client-lint check --package <id>`), `src/solutions/RulesBrowser` (rules-engine-r1 task 606, `--package rules-browser`), `src/client/code-pages/SemanticSearch`. Not covered: external SPA and office-addins (their fetch returns non-2xx on purpose).
- **Type resolution:** the runner generates a lint tsconfig per package (`.generated/`, gitignored) that extends the package tsconfig and points every `@spaarke/*` at sibling **source**, so nothing has to be built first. Third-party types come from each package's own `node_modules`, hence the `install` step.

### Run it

```bash
# once: toolchain, then the covered packages' dependencies (slow; ~7 min with 4-way parallel npm on a dev box)
npm install --legacy-peer-deps --no-audit --no-fund --prefix scripts/quality/client-lint
node scripts/quality/client-lint/client-lint.mjs install

node scripts/quality/client-lint/client-lint.mjs check                          # all packages; exit 0 = no new violations
node scripts/quality/client-lint/client-lint.mjs check --package spaarkeai      # one package (ids: see eslint.client.config.mjs)
node scripts/quality/client-lint/client-lint.mjs controls                       # must-fire / must-not-fire fixtures
node scripts/quality/client-lint/client-lint.mjs orphans                        # test files no Jest/Vitest config selects (also part of a whole-repo `check`)
```

`check` takes about 1 minute for all ten packages on a warm dev box (UI.Components is the longest at 10-65 s depending on machine load). CI runs `controls` then `check` in the standalone workflow `.github/workflows/client-lint.yml` (check `Client lint (type-aware ratchet)`). It runs on every PR and reports success without linting when no covered path changed, so it can be a required check without leaving unrelated PRs waiting; master pushes run it only when a covered path changed. It is a required check on master (ruleset 21824191 requires `Router` and `Client lint (type-aware ratchet)`).

### How suppressions work

Today's violations are recorded per file and rule in `scripts/quality/client-lint/eslint-suppressions.json` (ESLint bulk suppressions, ESLint 9.24+). A violation not covered by it fails the run. A suppression whose violation is gone **also fails** ("unused suppressions") so the file can only shrink.

- **You fixed existing debt:** `node scripts/quality/client-lint/client-lint.mjs prune`, then commit the smaller `eslint-suppressions.json` with the fix.
- **You added a violation:** fix it. If the condition is genuinely defensive (for example a dual-shape fetch), narrow the type or use `// eslint-disable-next-line @typescript-eslint/no-unnecessary-condition -- <reason>`. Do not hand-edit the JSON to add entries.
- **After moving or renaming a file with recorded findings:** run `client-lint.mjs baseline --package <id>` (re-records only that package, merging into the JSON and pruning the old path), then explain the diff in the PR.
- **Lockfiles:** on a dev box, `install` can rewrite a stale tracked `package-lock.json`; commit the regenerated lock (CI fails on a stale one: `npm install --package-lock-only --legacy-peer-deps` in that dir).
- **Re-baselining everything** (`client-lint.mjs baseline`) is rare and reviewed in the PR; the diff must be explained.
- **Controls:** `scripts/quality/client-lint/controls/` holds a dead `!res.ok` after `AuthenticatedFetchFn` (must fire) and `!res.ok` after `ResponseFetchFn` / raw `fetch` (must not).

#### Orphaned-test guard

`client-lint check` (the whole-repo run CI uses; `--package` runs skip it) first fails when a tracked `*.test|spec.ts(x)` file under `src/solutions/**` or `src/client/**` is selected by **no** Jest/Vitest config, so no runner ever executes it (GitHub #3927: two such files sat unnoticed). A file counts as covered when some config's `roots` + `testMatch` (and not `testPathIgnorePatterns`), or Vitest's `test.include` (and not `test.exclude`), select it; `node_modules` and `dist` paths are never checked. There is no baseline: the count is zero, so a new orphan fails the run.

- **Run alone:** `node scripts/quality/client-lint/client-lint.mjs orphans` (about 4 s, needs no install). `controls` also runs its must-fire / must-not-fire fixtures.
- **Fix an orphan:** move the file where a config's roots and `testMatch` select it (usually an `__tests__` folder). A package with no runner whose code a runner's consumer bundles gets its tests under that consumer (the #3868 and #3927 precedent); a new runner needs a CI job that runs it, which the guard does not check.
- **How configs are read:** as text, not imported (an import would need every solution's dependencies and a TypeScript loader). The fields must be plain string-array literals in one config object. These are reported as `UNREADABLE CONFIG` and fail the run (fail closed): a spread, a variable, more than one object that looks like a Jest config, `testRegex`, `rootDir`, `projects`; for Vitest, `root`, `test.dir`, a `test` block that is not one inline object, and a `mergeConfig` without an inline `test.include`. Simplify the config or extend `scripts/quality/client-lint/orphaned-tests.mjs`.
- **In CI:** `client-lint.yml` runs it on every PR or master push that changes a test file or a `jest.config.*` / `vitest.config.*` anywhere under `src/`, including folders the lint does not cover (a PCF, `office-addins`, ...). When the lint itself runs, the Ratchet step's whole-repo `check` runs the guard; otherwise the separate `Orphaned tests` step does, without installing anything.
- **Limit:** it proves a config *selects* the file, not that CI *invokes* that config. A package whose runner no workflow calls still passes. A Jest config kept in a `package.json` `jest` key, or Vitest settings kept in a `vite.config.*`, are not read: a test covered only that way is reported as an orphan (fail closed; none exist today). Not modelled, so a config using them would be reported as covering files it does not run (none of the 48 does): Jest `modulePathIgnorePatterns`, a `moduleFileExtensions` without `ts`, and path filters passed as CLI flags in a `test` script. Only `.ts` / `.tsx` test files are checked; `.js` / `.mjs` tests (a few exist under `src/solutions`) are not.

#### Catch policy

Besides `no-unnecessary-condition`, the same ratchet enforces that a `catch` handles the error, surfaces it to the user, or rethrows. Rules (all `error`, same baseline mechanism):

- `no-restricted-syntax` (selectors in `eslint.client.config.mjs`): an **empty or comment-only** catch; a catch whose **only statement is a `console.*` call**; a catch whose only statement is a **telemetry call** (`logTelemetryError`, `reportClientError`, `trackException`); a catch whose only statement is a **logger call** (`logger.*` / `this.logger.*` with `logError`, `logWarn`, `error`, `warn`). Telemetry-only and logger-only count as swallowing: the failure is recorded but the user and the caller never learn of it.
- `spaarke-client/catch-disable-needs-reason`: an `eslint-disable*` directive naming `no-restricted-syntax` must carry a reason.

**A flagged catch:** (1) handle it (fall back, retry, return an error result); (2) surface it (error state, toast, message bar) in addition to logging; or (3) rethrow / return a failure the caller checks. Logging plus real handling (e.g. `console.error(...)` then `return null`) is fine: only a catch that does nothing else is flagged.

**A deliberate swallow** (best-effort cache warm, optional telemetry, cleanup) needs a reasoned disable directly above the line ESLint reports: the `} catch {` line for an empty or comment-only catch, otherwise the catch's lone statement. Above `try {` it does nothing (unused-directive reporting is off, so nothing tells you):

```ts
try {
  await warmCache();
  // eslint-disable-next-line no-restricted-syntax -- best-effort cache warm; failure is harmless
} catch {
  /* intentionally ignored */
}

try {
  persistDraft();
} catch (e) {
  // eslint-disable-next-line no-restricted-syntax -- quota errors are expected; the draft also lives in state
  console.warn("draft not persisted", e);
}
```

A disable without ` -- <reason>` fails `catch-disable-needs-reason`, and so does a bare `// eslint-disable-next-line` with no rule list (it would silence every rule). Existing violations are baselined in `eslint-suppressions.json`; fixing one means `prune`. `controls` asserts exact must-fire counts per rule (`EXPECTED_FIRE` in `client-lint.mjs`), so adding or removing a catch-policy fixture means updating that table. If `controls` fails, the toolchain or the `@spaarke/auth` types regressed and a green `check` means nothing.

### Pre-commit

`.lintstagedrc.mjs` does **not** run this on commit: a typed program for even one file builds the whole package program (10-65 s for UI.Components alone), far over the pre-commit budget. Use `npm run lint:client` (or `check --package <id>`) before pushing changes to a covered package.

## PR Quality Gates (CI Router)

Every pull request to `master` runs the **CI Router** (`ci-router.yml`, check `Router`). It classifies the diff and dispatches a **blocking Tier 1** and an **advisory Tier 2**; a docs-only diff skips both. The `master` ruleset requires `Router` and `Client lint (type-aware ratchet)` (`client-lint.yml`). Verify with `gh api repos/spaarke-dev/spaarke/rules/branches/master`.

The legacy `sdap-ci.yml` pipeline was **retired on 2026-10-14** (archived at `docs/archive/workflows/`); the job-by-job mapping is in `projects/ci-cd-unit-test-remediation-r1/notes/sdap-ci-retirement.md`.

### CI Jobs

| Job | Workflow | What It Checks | Blocking? |
|-----|----------|---------------|-----------|
| **Compile (Debug)** | Tier 1 | Whole-solution `dotnet build` | Yes |
| **Arch Tests** | Tier 1 | Full NetArchTest suite (`tests/Spaarke.ArchTests`) | Yes |
| **Eval Gate**, **Tenant Isolation**, **Naming Conformance**, **Compose Fidelity Gate**, smoke + guard jobs | Tier 1 | Golden-utterance evals, I1–I5 invariants, naming, Compose round-trip, changed-surface/auth smoke, Xrm capability guard | Yes |
| **Format (changed C# files)** | Tier 1 | `scripts/quality/check-changed-cs-format.sh`: `dotnet format whitespace --folder --verify-no-changes` over the PR's changed `*.cs` under `src/` and `tests/` (<1 min, parallel) | Yes |
| **Client lint (type-aware ratchet)** | `client-lint.yml` | Typed ESLint ratchet over the client packages | Yes (required) |
| **Format**, **Lint** | Tier 2 | `dotnet format whitespace --verify-no-changes` over the whole solution (a backstop for the Tier 1 changed-files check); Prettier + PCF ESLint | Advisory |
| **Full Unit Tests (Debug)** | Tier 2 (pull requests); `ci-master-full-tests.yml` (master, hourly) | Whole unit suite in shards, two-pass retry classifier | **Blocking on `fail`** (see below) |
| **ADR Compliance**, **Plugin Size**, **Markdown Link Validator**, **Last Reviewed Stamp** | Tier 2 | As named; one "Tier 2 Advisory Report" PR comment | Advisory |
| **Dependencies audit** | `ci-standalone-checks.yml` | `dotnet list package --vulnerable --include-transitive` outside the accepted-risk list | Advisory (alert on master) |
| **Release build + BFF publish** | `ci-standalone-checks.yml` | Release build of the solution (FR-B07); BFF publish + `deployment-packages` artifact | Advisory (alert on master) |
| **Compose Client Gate** | `ci-standalone-checks.yml` | `@spaarke/compose-components` jest save-contract suite | Advisory (alert on master) |
| **Client typecheck** | `ci-standalone-checks.yml` | Shared-lib `tsc` builds + `Spaarke.AI.Widgets` `tsc --noEmit` | Advisory (alert on master) |
| **PCF ESLint** | `ci-standalone-checks.yml` | `eslint .` in `src/client/pcf` on every non-docs PR (Tier 2 `lint` runs only on SpaarkeAi/BFF changes) | Advisory (alert on master) |

**Unit-test verdict (blocking since 2026-12-23).** `Router` fails when the verdict is `fail`: a test method failed both passes of the run and is not in `tests/.known-unit-test-failures.json`, or the tests did not build or run, or a shard's verdict was lost. A test that fails once and passes on the retry does not count. A shard that was cancelled or timed out gives `no-verdict`, unless another shard reported `fail`. That fails `Router` too (since 2026-12-25): re-run the failed jobs (`gh run rerun <run-id> --failed`). If the same shard times out again, find the step where it stopped and fix the cause. After a `fail` caused by the runner, re-run all jobs. Fix a failing test or the code; delete a test when what it covers is gone. The known-failures list is only for a test that already fails on master at the merge base, with an issue number, and its entry is removed by the PR that fixes or deletes the test. Tests are identified by method (`Namespace.Class.Method`), not display name. Logic: `scripts/ci/classify-and-retry.ps1`, `unit-test-verdict.ps1`, `aggregate-unit-test-verdicts.ps1`, `select-blocking-failures.ps1`; controls: `tests/scripts/Unit-Test-Verdict.Tests.ps1`, `Select-BlockingFailures.Tests.ps1`.

Advisory does not mean ignorable. On master every red check raises a **quality alert** assigned to the owner, and a red `Router` on master raises `router-master` (`master-ci-alert.yml`). See [CI/CD Workflow Guide — How CI problems are surfaced](ci-cd-workflow.md#how-ci-problems-are-surfaced).

### Key Commands Run in CI

```bash
# Tier 2 lint
npx prettier --check "src/client/**/*.{ts,tsx}" --no-error-on-unmatched-pattern
cd src/client/pcf && node_modules/.bin/eslint .

# Tier 1 format of changed C# files (base = the commit you branched from) / Tier 2 format / Tier 1 arch tests
bash scripts/quality/check-changed-cs-format.sh origin/master
dotnet format whitespace --verify-no-changes
dotnet test tests/Spaarke.ArchTests/

# Standalone dependency audit
dotnet list Spaarke.sln package --vulnerable --include-transitive
```

### Performance Target

Spec budgets: Tier 1 p95 ≤ 3 min, Tier 2 p95 ≤ 8 min (see [CI/CD Workflow Guide](ci-cd-workflow.md)). The standalone checks run in parallel and do not hold the required check.

---

## Nightly Quality Pipeline

> **`nightly-quality.yml` removed** 2026-06-01 (commit `902bebc49c`, `github-actions-rationalization-r1` Wave C, D-03) — it was a `src/` regression blocker that NFR-01 forbade fixing in place. It has **no 1:1 successor**: SonarCloud analysis and the nightly Claude Code AI review are not run anywhere in this repo's CI today.

The current nightly sweep is `nightly-health.yml` (daily, 09:40 UTC). For full trigger details, manual dispatch options, and troubleshooting, see the [CI/CD Workflow Guide - Scheduled Workflows](ci-cd-workflow.md#scheduled-workflows).

### Jobs

| Job | Depends On | What It Does |
|-----|-----------|-------------|
| **flake-hunt** | — | Runs the unit test suite 3× sequentially; flags tests that didn't pass all 3 runs |
| **bundle-size** | — | Builds key client artifacts; flags >10% size regressions vs `.github/baseline-bundle-sizes.json` |
| **vuln-scan** | — | `dotnet list package --vulnerable --include-transitive` + `npm audit` on 3 key client packages |
| **full-integration** | — | Full, unfiltered `Spe.Integration.Tests` run |
| **coverage-observation** | — | Aggregated Cobertura coverage — observation only, never a gate (ADR-038) |
| **trivy-fs** | — | Filesystem Trivy scan; never fails the job |
| **dep-audit** | — | Full transitive `dotnet`/`npm` vulnerability audit across every `package-lock.json` root |
| **graph-app-role-parity** | — | Graph app-role parity check; self-skips today (its `NIGHTLY_*` secrets were never populated) |
| **report** | All above | Aggregates findings into a rolling GitHub issue, "Nightly Health — {date}" |

### Performance Target

Each job carries its own timeout (20–60 min); there is no single aggregate budget for the workflow.

### Manual Trigger

```bash
# Run nightly health on-demand via GitHub CLI
gh workflow run nightly-health.yml

# Also commit the current bundle sizes as the new baseline
gh workflow run nightly-health.yml -f update_baseline=true
```

---

## Weekly Quality Summary

> **`weekly-quality.yml` removed** 2026-06-01 (commit `902bebc49c`, D-03) — it depended on `nightly-quality.yml`'s artifacts and was also broken. It has **no successor that tracks the same metrics** (coverage %, new-violation count, TODO count, vulnerable-dependency count); that quality-trend report does not exist today. The closest current weekly reporting is:

| Workflow | Schedule | What It Reports |
|----------|----------|------------------|
| `report-workflow-health.yml` | Weekly, Monday 09:00 UTC | Rolling 7-day per-workflow success rate across every `.github/workflows/*.yml` — not a code-quality trend |
| `adr-audit.yml` | Weekly, Monday 09:00 UTC | Full NetArchTest ADR compliance scan — tracking issue |

---

## Quarterly Audit

Quarterly audits are a manual, comprehensive review of the entire quality system.

**Future:** A detailed quarterly audit runbook will be created as task 044 in the code-quality-and-assurance-r1 project. The runbook will cover:
- Full codebase audit against all ADRs
- Tool configuration review (are thresholds still appropriate?)
- Dependency health deep dive
- Quality trend analysis from weekly summaries
- Process improvement recommendations

---

## Claude Code Hooks

Claude Code hooks provide real-time quality feedback during AI-assisted development sessions. Configured in `.claude/settings.json`.

### Active Hooks

| Hook Event | Matcher | Script | Purpose |
|-----------|---------|--------|---------|
| `PostToolUse` | `Edit\|Write` | `scripts/quality/post-edit-lint.sh` | Returns lint findings for the edited file (advisory; runs in the background, findings arrive on the next turn) |
| `Stop` | (all) | `scripts/quality/task-quality-gate.sh` | Blocking quality gate over the session's changes when Claude ends a turn |

### How They Work

- **PostToolUse (Edit/Write)**: After Claude edits a `.ts`/`.tsx` or `.ps1` file, the hook runs the matching linter (ESLint from the nearest ESLint-config folder with that package's own `eslint`; PSScriptAnalyzer) and returns findings to Claude as `additionalContext`. It is registered with `"async": true`, so the edit never waits: Claude Code delivers the findings on the next turn. ESLint spends milliseconds on the rules but 11–20 s loading a package's config and plugins on Windows, which is why the old synchronous 4-second cap never produced a finding (fixed 2026-12-09). Each linter is capped at 60 s (`POST_EDIT_LINT_TIMEOUT`) with its process tree killed at the cap; repeated edits of one file lint only the latest (2 s debounce); at most 2 linters run at once across all sessions (`POST_EDIT_LINT_SLOTS`), and a run that waits more than 30 s for a slot is skipped. Advisory; never blocks. `.cs` is not linted per edit: the Stop gate and CI tier2 `format` cover C#.
- **Stop**: When Claude is about to end its turn, the gate checks the session's changes (edits vs `HEAD` plus untracked files): it builds each project that owns a changed `.cs` file, runs `tsc --noEmit` for each `tsconfig.json` that owns a changed `.ts`/`.tsx` file, lints changed files (advisory: `dotnet format whitespace --folder` per project, ESLint per config folder), and runs `tests/Spaarke.ArchTests` when C# changed. It **blocks** (exit 2, report on stderr) only on definite code failures: compiler errors, TypeScript errors located in a changed file, failing arch tests, or a new `projects/x-*` folder. Timeouts, file locks, restore errors and missing tools are warnings. It blocks at most once per stop (`stop_hook_active`); a failure that persists after that becomes a warning to the user. The build omits `-warnaserror` because `Directory.Build.props` owns the warning policy (as CI tier1 `compile` does). Run it by hand with `bash scripts/quality/task-quality-gate.sh </dev/null`. This complements, and does not replace, the `task-execute` Step 9.5 quality gates.

---

## Agent Code-Navigation Tools

Agents navigate code with Grep, Glob and Read. No language server or semantic index is configured for agent sessions.

### C# language server (LSP plugin) — evaluated, not adopted (2026-11-16)

The per-session plugin `csharp-lsp@claude-plugins-official`, which runs `csharp-ls`, was trialled A/B against Grep-only on `Sprk.Bff.Api`. The trial used 10 real-session questions (find references, find implementations, receiver type, signature change) with compiler-checked answers, the same Sonnet model in both arms, and the three gates in `projects/reuse-governance-tightening-r1/design.md` §7.6.
- **Result:** all three gates passed, with no gain. Both arms scored 10/10 and had zero false "no references". With LSP, the agent made 29 tool calls against Grep's 16, cost 1.6× as much and took 6× the wall time.
- **Per-session load:** about 1.9 GB of memory and a 3-minute cold start while it loads `Spaarke.sln`. Its 60-second request limit times out until the load finishes, and an agent that is not told to retry falls back to Grep.
- **Decision (owner): do not adopt** — neither project-wide nor as a documented opt-in.
- **When to evaluate again:** if navigation questions on overloaded or generic names (`ExecuteAsync`, `Validate`, extension methods) become a real source of wrong answers, or the plugin's cold start or request limit changes. Rerunning it takes about an hour. The full record, the question set, the harness and the steps to repeat it are in `projects/reuse-governance-tightening-r1/notes/csharp-lsp-trial.md`.

A **shared** LSP / semantic-index sidecar serving every worktree was rejected separately, on staleness (`projects/reuse-governance-tightening-r1/design.md` §10, item 6).

---

## AI-Assisted PR Reviews

Two AI review tools provide automated PR feedback:

### CodeRabbit

- **Trigger**: Automatically reviews every PR
- **Focus**: Line-by-line code review, bug detection, style suggestions
- **Config**: `.coderabbit.yaml` (if configured)
- **Status**: Advisory (comments on PR, does not block merge)

### Claude Code Action — removed

There is **no** GitHub Actions workflow running an AI PR-review action in this repo today. `claude-code-review.yml` was removed 2026-05-26 (commit `4edce041ef`) — it required a missing `ANTHROPIC_API_KEY` secret (so it could never complete a review) and duplicated ADR coverage already enforced by:
- the `code-review` skill — mandatory at `task-execute` Step 9.5 per root `CLAUDE.md` §4
- the `adr-check` skill — direct ADR validation via `/adr-check`
- `task-execute` rigor levels — explicit ADR loading per task

CodeRabbit's PR comments are therefore the only automated AI review on a PR today; the `code-review`/`adr-check` skills provide the architecture-level analysis that `claude-code-review.yml` used to add.

---

## UI Testing (Step 9.7)

### Requirements

| Requirement | Check |
|-------------|-------|
| Claude Code 2.0.73+ | `claude --version` |
| Google Chrome | Not Edge/Brave |
| Claude in Chrome extension 1.0.36+ | Chrome extensions |
| Claude Code started with `--chrome` | `claude --chrome` |

### When UI Testing Triggers

```
IF ALL conditions met:
  ✓ Task tags include: pcf, frontend, fluent-ui, e2e-test
  ✓ Claude Code has Chrome integration
  ✓ Deployment completed
  ✓ Task has UI tests or UI acceptance criteria

THEN:
  👤 PROMPT: "UI tests defined. Run browser-based testing? [Y/n]"
```

### What Claude Can Do Autonomously

| Action | Automated | Example |
|--------|-----------|---------|
| Navigate | ✅ Yes | Open D365 form |
| Click | ✅ Yes | Click buttons, menus |
| Type | ✅ Yes | Fill form fields |
| Read | ✅ Yes | Check text, DOM |
| Console | ✅ Yes | Detect errors |
| Screenshot | ✅ Yes | Capture states |
| Record GIF | ✅ Yes | Demo flows |
| Login | ❌ Manual | User authenticates |
| CAPTCHA | ❌ Manual | User solves |
| MFA | ❌ Manual | User completes |

### Defining UI Tests

**In Task POML**:
```xml
<ui-tests>
  <test name="Component Renders">
    <url>https://org.crm.dynamics.com/main.aspx?...</url>
    <steps>
      <step>Verify control is visible</step>
      <step>Check console for errors</step>
    </steps>
    <expected>Control renders without errors</expected>
  </test>

  <test name="Dark Mode (ADR-021)">
    <steps>
      <step>Toggle dark mode</step>
      <step>Verify colors adapt</step>
    </steps>
    <expected>All colors use semantic tokens</expected>
  </test>
</ui-tests>
```

**In Project CLAUDE.md**:
```markdown
## UI Testing Context

### Environment URLs
| Environment | URL |
|-------------|-----|
| Dev | https://spaarke-dev.crm.dynamics.com |
| Staging | https://spaarke-staging.crm.dynamics.com |

### Common Navigation
- Account form: `/main.aspx?appid={id}&pagetype=entityrecord&etn=account`
```

### Example UI Test Flow

```
Claude: "UI tests defined for this task. Run browser-based testing? [Y/n]"

User: "y"

Claude: "Opening https://spaarke-dev.crm.dynamics.com/...
         Please log in if prompted."

[User logs in]

User: "logged in"

Claude: "✅ Logged in. Starting tests...

1. Navigating to Account form...
   ✅ AISummaryPanel control visible

2. Checking console...
   ✅ No errors detected

3. Testing dark mode...
   → Toggling dark mode setting
   ✅ Background adapted
   ✅ Text colors adapted
   ✅ No hard-coded colors

4. Testing refresh button...
   ✅ Loading indicator appeared
   ✅ Data refreshed in 1.2s

UI Test Results: ✅ All 4 tests passed"
```

### Invoking Manually

```bash
# Start session with Chrome
claude --chrome

# Run UI tests
/ui-test

# Or natural language
"Test the PCF control in the browser"
"Check dark mode compliance"
"Record a demo of the upload flow"
```

---

## Repository Cleanup (Task 090)

### When It Runs

Repository cleanup is part of the **mandatory project wrap-up task** (Task 090):

```
Task 090: Project Wrap-up
  │
  ├─ Step 1: Run final quality gates
  │     ├─ /code-review on all project code
  │     └─ /adr-check on all project code
  │
  ├─ Step 2: Run repository cleanup  ← repo-cleanup skill
  │     ├─ /repo-cleanup projects/{project-name}
  │     ├─ Review cleanup report
  │     └─ 👤 USER: Approve removals
  │
  ├─ Steps 3-6: Update documentation
  │
  └─ Complete project
```

### What Gets Cleaned

| Location | Action | Human Approval |
|----------|--------|----------------|
| `notes/debug/` | Remove | Yes |
| `notes/spikes/` | Remove | Yes |
| `notes/drafts/` | Remove | Yes |
| `notes/scratch.md` | Remove | Yes |
| `notes/handoffs/` | Archive to `.archive/` | Yes |
| `notes/lessons-learned.md` | Keep | N/A |

### What's Preserved

| Location | Reason |
|----------|--------|
| `spec.md` | Original design intent |
| `README.md` | Project documentation |
| `plan.md` | Implementation record |
| `CLAUDE.md` | AI context |
| `tasks/*.poml` | Task history |
| `notes/lessons-learned.md` | Knowledge capture |

### Example Cleanup Report

```markdown
## Repository Cleanup Report

**Scope**: projects/ai-doc-summary
**Mode**: Project Completion

### Summary
| Category | Found | Auto-Fixable |
|----------|-------|--------------|
| Ephemeral Files | 8 | 8 |
| Structure | 0 | 0 |

### Ephemeral Files (Safe to Remove)
| File/Directory | Reason | Size |
|----------------|--------|------|
| notes/debug/api-trace.md | Debug session | 12KB |
| notes/spikes/embedding-test.ts | Exploratory | 4KB |
| notes/drafts/design-v1.md | Superseded | 8KB |

### Recommended Actions
1. Remove 8 ephemeral files (24KB total)
2. Archive notes/handoffs/ to .archive/

Proceed with cleanup? (y/n)
```

### Invoking Manually

```bash
# Project completion cleanup
/repo-cleanup projects/{project-name}

# Full repository audit
/repo-cleanup

# Pre-merge check
/repo-cleanup --mode=pre-merge
```

---

## Module-Specific Test Guidance

This section defines **which tests to run when you modify code in a specific module**. Each subsection lists the relevant test projects, run commands, and what the tests validate.

### Test Project Inventory

| Test Project | Path | Framework | Covers |
|-------------|------|-----------|--------|
| **Sprk.Bff.Api.Tests** | `tests/unit/Sprk.Bff.Api.Tests/` | xUnit + Moq + FluentAssertions + WireMock.Net | BFF API endpoints, services, filters, infrastructure |
| **Spaarke.Core.Tests** | `tests/unit/Spaarke.Core.Tests/` | xUnit + FluentAssertions | Shared .NET library (Spaarke.Core) |
| **Spe.Integration.Tests** | `tests/integration/Spe.Integration.Tests/` | xUnit + FluentAssertions + Moq + Mvc.Testing | End-to-end API integration (auth, AI, reporting, RAG) |
| **Spaarke.ArchTests** | `tests/Spaarke.ArchTests/` | xUnit + NetArchTest.Rules | ADR compliance via architecture reflection tests |
| **E2E (Playwright)** | `tests/e2e/` | Playwright + TypeScript | Browser-based PCF control and add-in testing |

### For BFF API Endpoints

**When you modify**: `src/server/api/Sprk.Bff.Api/Api/` (endpoint definitions, route handlers)

**Run these tests**:
```bash
# Unit tests for endpoint logic
dotnet test tests/unit/Sprk.Bff.Api.Tests/ --filter "FullyQualifiedName~Api"

# Integration tests for endpoint behavior (auth, HTTP pipeline)
dotnet test tests/integration/Spe.Integration.Tests/

# Architecture tests (ADR-001 Minimal API, ADR-008 endpoint filters)
dotnet test tests/Spaarke.ArchTests/
```

**Key test files**:
- `tests/unit/Sprk.Bff.Api.Tests/EndpointGroupingTests.cs` -- endpoint registration and grouping
- `tests/unit/Sprk.Bff.Api.Tests/HealthAndHeadersTests.cs` -- health check and response headers
- `tests/unit/Sprk.Bff.Api.Tests/AuthorizationTests.cs` -- auth filter behavior
- `tests/unit/Sprk.Bff.Api.Tests/CorsAndAuthTests.cs` -- CORS and authentication
- `tests/unit/Sprk.Bff.Api.Tests/Api/` -- endpoint-specific tests (Agent, AI, ExternalAccess, Reporting, etc.)
- `tests/integration/Spe.Integration.Tests/AuthorizationIntegrationTests.cs` -- authorization end-to-end

**ADR constraints validated**: ADR-001 (Minimal API), ADR-008 (endpoint filters for auth), ADR-010 (DI minimalism)

### For AI Pipeline

**When you modify**: `src/server/api/Sprk.Bff.Api/Services/Ai/` (orchestration, tools, playbooks, RAG, semantic search)

**Run these tests**:
```bash
# Unit tests for AI services (60+ test files)
dotnet test tests/unit/Sprk.Bff.Api.Tests/ --filter "FullyQualifiedName~Services.Ai"

# Integration tests for AI endpoints and tool framework
dotnet test tests/integration/Spe.Integration.Tests/ --filter "FullyQualifiedName~Analysis|FullyQualifiedName~ToolFramework|FullyQualifiedName~Playbook|FullyQualifiedName~Rag|FullyQualifiedName~SemanticSearch"
```

**Key test areas** (under `tests/unit/Sprk.Bff.Api.Tests/Services/Ai/`):
- `AnalysisOrchestrationServiceTests.cs` -- core AI orchestration
- `PlaybookOrchestrationServiceTests.cs` -- frozen playbook engine scheduling and dispatch (Insights family; `PlaybookExecutionEngineTests.cs` was deleted with its subject at redesign-r1 task 044)
- `Chat/` -- chat agent, agent-turn loop, confirmation gate, elicitation, context resolution, session management, streaming, middleware (legacy `Chat/Tools/` deleted at task 036; typed tool-handler tests live under `Handlers/`)
- `Nodes/` -- execution graph node executors (AI analysis, condition, email, task, notification, record update)
- `Tools/` -- Dataverse update tool, communication tool handlers
- `Rag*.cs` -- RAG indexing pipeline, query builder, service
- `SemanticSearch/` -- search filter builder, semantic search service
- `Visualization/` -- visualization service rendering
- `PromptSchema*.cs` -- prompt template rendering and override merging

**Integration test files**:
- `tests/integration/Spe.Integration.Tests/AnalysisEndpointsIntegrationTests.cs` -- analysis streaming and enqueue
- `tests/integration/Spe.Integration.Tests/ToolFrameworkIntegrationTests.cs` -- tool handler resolution
- `tests/integration/Spe.Integration.Tests/PlaybookExecutionIntegrationTests.cs` -- playbook end-to-end
- `tests/integration/Spe.Integration.Tests/RagDedicatedDeploymentTests.cs` -- RAG with dedicated index
- `tests/integration/Spe.Integration.Tests/RagSharedDeploymentTests.cs` -- RAG with shared index
- `tests/integration/Spe.Integration.Tests/SemanticSearch/` -- semantic search integration
- `tests/integration/Spe.Integration.Tests/Api/Ai/` -- chat endpoints, knowledge base, re-analysis, upload integration

**ADR constraints validated**: ADR-013 (AI tool framework; extend BFF, not separate service)

### For PCF Controls

**When you modify**: `src/client/pcf/{ControlName}/` (TypeScript/React PCF controls)

**Run these tests**:
```bash
# Lint and format check (mandatory before commit)
cd src/client/pcf && npx eslint . --max-warnings 0
npx prettier --check "src/client/pcf/**/*.{ts,tsx}"

# E2E tests for specific controls (requires Playwright and environment setup)
cd tests/e2e && npx playwright test --project=edge specs/spe-file-viewer/
cd tests/e2e && npx playwright test --project=edge specs/universal-dataset-grid/
```

**Available E2E test specs** (under `tests/e2e/specs/`):
- `spe-file-viewer/` -- SpeFileViewer control (document viewing)
- `universal-dataset-grid/` -- UniversalDatasetGrid control (dataset display)
- `outlook-addins/` -- Outlook add-in save and share flows
- `word-addins/` -- Word add-in task pane
- `secure-project/` -- Secure project access, invitation, revocation, closure
- `secure-project-creation/` -- Secure project creation flow
- `quickcreate-flow.spec.ts` -- Quick create dialog

**Page objects** (under `tests/e2e/pages/`):
- `BasePCFPage.ts` -- base page for all PCF control tests
- `controls/SpeFileViewerPage.ts` -- SpeFileViewer page object
- `controls/UniversalDatasetGridPage.ts` -- UniversalDatasetGrid page object
- `addins/OutlookTaskPanePage.ts`, `WordTaskPanePage.ts` -- Office add-in page objects

**Playwright configuration**: `tests/e2e/config/playwright.config.ts` (Edge primary, 60s timeout, Power Apps URLs)

**PCF controls in the codebase**: AssociationResolver, DocumentRelationshipViewer, RelatedDocumentCount, ScopeConfigEditor, SemanticSearchControl, SpaarkeGridCustomizer, UniversalDatasetGrid, UniversalQuickCreate, VisualHost (AIMetadataExtractor and DrillThroughWorkspace deleted 2026-07, ai-architecture-redesign-r1; EmailProcessingMonitor deleted 2026-09-25; UpdateRelatedButton deleted 2026-12-16)

**ADR constraints validated**: ADR-006 (PCF over webresources), ADR-012 (shared component library), ADR-021 (Fluent UI v9, dark mode), ADR-022 (PCF uses React 16 platform libraries)

### For the Dataverse Write Path *(updated 2026-09-25 — ADR-002: no plugins; invariants server-side)*

Spaarke ships **no Dataverse plugins** — there is no plugin project or plugin test project (the `Spaarke.Plugins` / `Spaarke.Plugins.Tests` projects previously listed here never existed). Record invariants live in the BFF server-side write path ([ADR-002](../adr/ADR-002-no-heavy-plugins.md) WP-1…WP-8; [`DATAVERSE-WRITE-PATH-ARCHITECTURE.md`](../architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md)), so they are tested with the BFF: invariant owners in `Sprk.Bff.Api.Tests`, write-path seams in `Spe.Integration.Tests`.

**Run these tests**:
```bash
# Architecture tests (ADR-002 zero-plugin guard)
dotnet test tests/Spaarke.ArchTests/ --filter "DisplayName~ADR-002"
```

**Key test file**: `tests/Spaarke.ArchTests/ADR002_PluginTests.cs` -- repo-wide zero-plugin guard (see Architecture Test Inventory below).

### For Shared Libraries (Spaarke.Core, Spaarke.Dataverse)

**When you modify**: `src/server/shared/Spaarke.Core/` or `src/server/shared/Spaarke.Dataverse/`

**Run these tests**:
```bash
# Core library unit tests
dotnet test tests/unit/Spaarke.Core.Tests/

# BFF API tests (depend on Core and Dataverse libraries)
dotnet test tests/unit/Sprk.Bff.Api.Tests/

# Architecture tests (validate DI and Graph isolation)
dotnet test tests/Spaarke.ArchTests/
```

**Key test files**:
- `tests/unit/Spaarke.Core.Tests/DesktopUrlBuilderTests.cs` -- URL construction utilities
- `tests/Spaarke.ArchTests/ADR007_GraphIsolationTests.cs` -- Graph SDK types don't leak above facade
- `tests/Spaarke.ArchTests/ADR009_CachingTests.cs` -- Redis-first caching

**ADR constraints validated**: ADR-007 (Graph isolation in facade), ADR-009 (Redis-first caching), ADR-010 (DI minimalism)

### For Infrastructure and Auth

**When you modify**: `src/server/api/Sprk.Bff.Api/Infrastructure/` (DI modules, Graph auth, resilience, streaming)

**Run these tests**:
```bash
# Infrastructure-specific unit tests
dotnet test tests/unit/Sprk.Bff.Api.Tests/ --filter "FullyQualifiedName~Infrastructure"

# Auth and DI architecture tests
dotnet test tests/Spaarke.ArchTests/ --filter "DisplayName~ADR-008|DisplayName~ADR-010"

# Integration tests (auth pipeline, CORS)
dotnet test tests/integration/Spe.Integration.Tests/ --filter "FullyQualifiedName~Authorization"
```

**Key test files**:
- `tests/unit/Sprk.Bff.Api.Tests/Infrastructure/DataverseWebApiThreadSafetyTests.cs` -- thread safety
- `tests/unit/Sprk.Bff.Api.Tests/Infrastructure/Resilience/` -- circuit breaker and retry policies
- `tests/unit/Sprk.Bff.Api.Tests/Infrastructure/Streaming/` -- SSE streaming
- `tests/unit/Sprk.Bff.Api.Tests/Infrastructure/Json/` -- JSON serialization
- `tests/Spaarke.ArchTests/ADR008_AuthorizationTests.cs` -- endpoint filter auth enforcement
- `tests/Spaarke.ArchTests/ADR010_DITests.cs` -- DI registration patterns, singleton enforcement, options POCO validation

### For Background Jobs and Workers

**When you modify**: `src/server/api/Sprk.Bff.Api/Services/Jobs/` or `src/server/api/Sprk.Bff.Api/BackgroundServices/`

**Run these tests**:
```bash
# Job processor and worker tests
dotnet test tests/unit/Sprk.Bff.Api.Tests/ --filter "FullyQualifiedName~Job|FullyQualifiedName~Worker"
```

**Key test files**:
- `tests/unit/Sprk.Bff.Api.Tests/Services/Jobs/` -- job processing logic
- `tests/unit/Sprk.Bff.Api.Tests/Workers/` -- background worker tests

---

## Test Selection Matrix

Given a changed file path, this matrix determines which test projects to execute.

| Changed File Pattern | Unit Tests | Integration Tests | Arch Tests | E2E Tests |
|---------------------|-----------|-------------------|-----------|-----------|
| `src/server/api/Sprk.Bff.Api/Api/**` | `Sprk.Bff.Api.Tests` (filter: `Api`) | `Spe.Integration.Tests` | `Spaarke.ArchTests` | -- |
| `src/server/api/Sprk.Bff.Api/Services/Ai/**` | `Sprk.Bff.Api.Tests` (filter: `Services.Ai`) | `Spe.Integration.Tests` (filter: `Analysis\|ToolFramework\|Playbook\|Rag\|SemanticSearch`) | -- | -- |
| `src/server/api/Sprk.Bff.Api/Services/**` (non-AI) | `Sprk.Bff.Api.Tests` (filter: `Services`) | `Spe.Integration.Tests` | -- | -- |
| `src/server/api/Sprk.Bff.Api/Infrastructure/**` | `Sprk.Bff.Api.Tests` (filter: `Infrastructure`) | `Spe.Integration.Tests` (filter: `Authorization`) | `Spaarke.ArchTests` (filter: `ADR-008\|ADR-010`) | -- |
| `src/server/api/Sprk.Bff.Api/Program.cs` | `Sprk.Bff.Api.Tests` | `Spe.Integration.Tests` | `Spaarke.ArchTests` | -- |
| `src/server/shared/Spaarke.Core/**` | `Spaarke.Core.Tests` + `Sprk.Bff.Api.Tests` | -- | `Spaarke.ArchTests` (filter: `ADR-007\|ADR-009`) | -- |
| `src/server/shared/Spaarke.Dataverse/**` | `Sprk.Bff.Api.Tests` | `Spe.Integration.Tests` | `Spaarke.ArchTests` (filter: `ADR-007`) | -- |
| `src/client/pcf/**` | -- | -- | -- | `tests/e2e/` (matching control spec) |
| `src/client/code-pages/**` | -- | -- | -- | -- (manual or UI test via Step 9.7) |
| `src/client/shared/**` | -- | -- | -- | `tests/e2e/` (all control specs, since shared components affect all) |

### How to Use This Matrix

1. Identify which files your task modifies (from `current-task.md` or `git diff`)
2. Look up each file pattern in the matrix
3. Run the **union** of all required test projects
4. When in doubt, run the full suite: `dotnet test`

### Quick Reference Commands

```bash
# Run ALL .NET tests (safest option)
dotnet test

# Run all tests with coverage collection
dotnet test --collect:"XPlat Code Coverage" --settings config/coverlet.runsettings

# Run a specific test project
dotnet test tests/unit/Sprk.Bff.Api.Tests/
dotnet test tests/unit/Spaarke.Core.Tests/
dotnet test tests/integration/Spe.Integration.Tests/
dotnet test tests/Spaarke.ArchTests/

# Run tests matching a filter
dotnet test --filter "FullyQualifiedName~Services.Ai"
dotnet test --filter "DisplayName~ADR-002"

# Run E2E tests (requires Playwright setup)
cd tests/e2e && npx playwright test --project=edge

# Run E2E for a specific control
cd tests/e2e && npx playwright test --project=edge specs/universal-dataset-grid/

# Generate coverage report
dotnet test --collect:"XPlat Code Coverage" --settings config/coverlet.runsettings
reportgenerator -reports:**/coverage.cobertura.xml -targetdir:coverage-report
```

---

## Coverage Targets

Coverage is collected via Coverlet (configured in `config/coverlet.runsettings`). The `Include` filter covers: `[Sprk.Bff.Api]*`, `[Spaarke.Core]*`, `[Spaarke.Dataverse]*` (it also lists `[Spaarke.Plugins]*`, which matches no assembly — Spaarke ships no plugins, ADR-002). Test assemblies and `Program.cs` are excluded.

### Per-Module Coverage Targets

| Module | Source Path | Target | Rationale |
|--------|-----------|--------|-----------|
| **Core services** (SpeFileStore, auth, caching) | `src/server/shared/Spaarke.Core/` | **80%+** | Critical shared infrastructure; high reuse surface |
| **BFF API endpoints** | `src/server/api/Sprk.Bff.Api/Api/` | **70%+** | Route handlers; integration tests cover remaining paths |
| **AI pipeline services** | `src/server/api/Sprk.Bff.Api/Services/Ai/` | **70%+** | Complex orchestration; some paths require live AI services |
| **Infrastructure** (DI, auth, resilience) | `src/server/api/Sprk.Bff.Api/Infrastructure/` | **60%+** | Framework glue code; some paths only exercised at runtime |
| **Dataverse abstractions** | `src/server/shared/Spaarke.Dataverse/` | **60%+** | Thin wrappers over SDK; mocking limited by CRM SDK |
| **Utility/helper classes** | (scattered) | **90%+** | Pure functions; easy to test exhaustively |
| **PCF controls** (TypeScript) | `src/client/pcf/` | **Lint + E2E** | No unit test framework configured; quality enforced via ESLint strict mode + Playwright E2E |
| **Code Pages** (React 18) | `src/client/code-pages/` | **Lint + manual** | Quality enforced via ESLint/Prettier + UI testing (Step 9.7) |

### Checking Coverage

```bash
# Run tests with coverage
dotnet test --collect:"XPlat Code Coverage" --settings config/coverlet.runsettings

# Generate HTML report
reportgenerator -reports:**/coverage.cobertura.xml -targetdir:coverage-report

# Open report
start coverage-report/index.html
```

SonarCloud tracks coverage trends automatically during nightly runs. Dashboard: `https://sonarcloud.io/project/overview?id=spaarke-dev_spaarke`

---

## Architecture Test Enforcement

Architecture tests (`tests/Spaarke.ArchTests/`) use **NetArchTest.Rules** to enforce ADR compliance at build time. These tests run in CI (code-quality job) and block PR merges on failure.

### Architecture Test Inventory

| Test File | ADR | What It Enforces |
|-----------|-----|-----------------|
| `ADR001_MinimalApiTests.cs` | ADR-001 | No Functions or Durable Task packages and no Function-attributed methods inside the BFF assembly |
| `ADR002_PluginTests.cs` | ADR-002 | Repo-wide **zero-plugin guard** *(2026-09-25)*: no `IPlugin` types; no CrmSdk packages, net4x projects, or `.snk` files; no ILMerge/ILRepack; no plugin registrations in solution XML; no `src/dataverse/plugins` directory. Also: BFF contains no plugin-named types and BFF endpoints reference no `IPlugin` |
| `ADR007_GraphIsolationTests.cs` | ADR-007 | Graph SDK types do not leak above the SpeFileStore facade layer |
| `ADR008_AuthorizationTests.cs` | ADR-008 | Authorization uses endpoint filters, not global middleware |
| `ADR009_CachingTests.cs` | ADR-009 | Redis-first caching; no hybrid L1 cache without profiling justification |
| `ADR010_DITests.cs` | ADR-010 | Expensive resources are Singleton; 1:1 interface ceiling enforced; feature modules use extension methods; Options classes are POCOs |

### How Architecture Tests Work

Architecture tests reflect over compiled assemblies (primarily `Sprk.Bff.Api.dll`) and validate structural constraints:

1. **Dependency checks** -- verify that forbidden namespaces are not referenced (e.g., no `Microsoft.Azure.WebJobs` per ADR-001)
2. **Type checks** -- verify type relationships (e.g., no 1:1 interfaces growing unchecked per ADR-010)
3. **Source scanning** -- some tests read source files to validate patterns (e.g., DI registration lifetimes in ADR-010)
4. **Ceiling assertions** -- some constraints use ceiling values that must not increase (e.g., `knownOneToOneCeiling = 76` for 1:1 interfaces)

### When Architecture Tests Fail

| Failure | Meaning | Resolution |
|---------|---------|------------|
| "Found dependency on forbidden namespace" | Code references a banned package | Remove the dependency; use the ADR-approved alternative |
| "1:1 interface mapping count increased" | New interface added without justification | Either register concrete per ADR-010 or update the ceiling with documentation |
| "Expensive resource registered as Scoped/Transient" | Singleton-required service has wrong lifetime | Change to `AddSingleton<>()` in DI module |
| "Directly instantiates HttpClient" | Bypasses IHttpClientFactory | Inject `IHttpClientFactory` instead of `new HttpClient()` |

### Running Architecture Tests

```bash
# Run all architecture tests
dotnet test tests/Spaarke.ArchTests/

# Run tests for a specific ADR
dotnet test tests/Spaarke.ArchTests/ --filter "DisplayName~ADR-001"
dotnet test tests/Spaarke.ArchTests/ --filter "DisplayName~ADR-002"
dotnet test tests/Spaarke.ArchTests/ --filter "DisplayName~ADR-010"

# Run as part of CI code-quality check
dotnet test tests/Spaarke.ArchTests/ --logger "trx;LogFileName=arch-test-results.trx"
```

### Adding New Architecture Tests

When a new ADR is created that has enforceable structural constraints:

1. Create `tests/Spaarke.ArchTests/ADR{NNN}_{Name}Tests.cs`
2. Reference the BFF API assembly: `typeof(Program).Assembly`
3. Use `NetArchTest.Rules.Types.InAssembly()` for dependency and type checks
4. Use source-file scanning for pattern checks (see `ADR010_DITests.cs` for example)
5. Add the test to the inventory table above
6. Architecture tests run in CI automatically -- no workflow changes needed

---

## BFF Test Suite Repair Lessons (2026-06-01 — r2 codification)

> **Source**: `projects/sdap.bff.api-test-suite-repair-r2/` Phase 4 Tracks C and E.
> **Codifies**: FR-07 (procedure-doc update obligation), FR-09 (anti-drift findings cross-reference), FR-13 (TestClock pattern).
> **Evidence base**:
> - [Phase 4 Track E — Anti-drift effectiveness report](../../projects/sdap.bff.api-test-suite-repair-r2/baseline/phase4-track-e-anti-drift-report-2026-06-01.md)
> - [Phase 4 Track C — TestClock + seeded-Guid PoC findings](../../projects/sdap.bff.api-test-suite-repair-r2/baseline/phase4-track-c-testclock-poc-2026-06-01.md)
> - [ADR-032 — BFF Null-Object Kill-Switch Pattern](../../.claude/adr/ADR-032-bff-nullobject-kill-switch.md)
>
> r2 closed 20 r1 ledger entries (5 HIGH + 8 MED + 7 LOW) across 19 commits and exposed three repeatable pre-execution governance gaps. These four subsections codify the patterns so future BFF-touching projects inherit them without re-discovery. Phase 5 task 080 is the canonical merge of these lessons into this procedure doc.

### Asymmetric-Registration Pre-Commit Check (Lesson #1)

**Source**: r2 task 011 RB-T028 cluster + [`asymmetric-registration-inventory-2026-06-01.md`](../../projects/sdap.bff.api-test-suite-repair-r2/baseline/asymmetric-registration-inventory-2026-06-01.md) + [ADR-032 §10](../../.claude/adr/ADR-032-bff-nullobject-kill-switch.md#pr-review-checklist-governance-enforcement--phase-5-of-source-project-codifies-in-docsproceduretesting-and-code-qualitymd).

**Why this lives here**: `CLAUDE.md` §10 bullet 6 says "endpoints that map unconditionally must have unconditional service registration." That catches the **Tier 1 BLOCKING** category (8 of 13 services in r2's inventory) but **misses the Tier 1.5 LATENT** category (5 of 13 — endpoint unconditional + conditional service injected as `[FromServices]` parameter, with or without `IServiceX? = null` nullable default). The Tier 1.5 anti-pattern compiles, local tests pass when the feature flag is on, and fails only at startup metadata-generation when the flag is off. The rule wording was insufficient prevention; r2 task 011 discovered the latent surface AFTER execution began, through 4 follow-up commits (`d932f355`, `43ca4f9b`, `dbd3888e`, `56e74b84`). The static-scan recipe below makes it author-side preventable.

**When to run**: Before opening any PR that adds a new service registration to a `*Module.cs` DI helper under `src/server/api/Sprk.Bff.Api/Infrastructure/DI/`. Also run if the PR adds a new endpoint that depends on an existing conditional service.

**The 4-step static-scan recipe** (lifted from ADR-032 §10):

1. **Enumerate conditional registrations**:

   ```bash
   rg -t cs -n "if .*Enabled" src/server/api/Sprk.Bff.Api/Infrastructure/DI/
   ```

   Each match identifies a candidate conditional service (`AddScoped<IServiceX, ServiceX>()` inside an `if (flag)` block).

2. **Enumerate endpoint consumers** for each conditional service `IServiceX`:

   ```bash
   # find endpoint param injection of conditional services
   rg -t cs -n "[\s,(]IServiceX\s+\w+[,)]" src/server/api/Sprk.Bff.Api/Api/
   ```

3. **Verify endpoint-map symmetry**. For each consumer match, locate the `app.MapXxxEndpoints()` call in `EndpointMappingExtensions.cs` (or equivalent). Confirm whether that map call is itself inside an `if (flag)` block.

4. **Classify and choose remediation**:

   | Endpoint map | Service registration | Classification | Required action |
   |---|---|---|---|
   | Unconditional | Unconditional | Symmetric (safe) | None |
   | Conditional | Conditional (same flag) | Symmetric-gated | None |
   | Unconditional | Conditional | **Tier 1.5 anti-pattern** | Apply one of three remediations below |
   | Conditional | Unconditional | Asymmetric (wasteful, not broken) | Optional cleanup |

**Three remediations for Tier 1.5** (decision per ADR-032):

- **(a) Promote service to unconditional** — preferred when the service has zero AI/external deps. See ADR-010 DI minimalism + ADR-032 §4.4.
- **(b) Apply Null-Object kill-switch** — when the service has conditional deps preventing unconditional registration. See ADR-032 §4.1–4.3 + `FeatureDisabledException` + endpoint catch + 503 ProblemDetails.
- **(c) Refactor endpoint signature** — consume a different service that doesn't have the conditional surface. See r2's `KnowledgeBaseEndpoints` B8 refactor (commit `5613b8ad`) where the endpoint stopped injecting `SearchIndexClient` directly and consumed only `IRagService`.

**Anti-pattern to avoid (do not do this)**:

```csharp
// FAILS metadata-gen at startup when DocumentIntelligence:Enabled=false
app.MapGet("/api/finance/invoices/search", async (
    string query,
    IInvoiceSearchService searchService) =>  // ← conditional service as hard param
{ ... });

// In FinanceModule:
if (documentIntelligenceEnabled)
{
    services.AddScoped<IInvoiceSearchService, InvoiceSearchService>();
}
// else: NOT registered → endpoint metadata-gen fails
```

`IInvoiceSearchService? = null` does **not** suppress the failure. The .NET 8 minimal-API metadata generator resolves the dependency at startup independent of the runtime null-check.

**Cross-references**:
- [`.claude/adr/ADR-032-bff-nullobject-kill-switch.md`](../../.claude/adr/ADR-032-bff-nullobject-kill-switch.md) — full pattern definition + the 3 remediation choices.
- [`.claude/constraints/bff-extensions.md` § F](../../.claude/constraints/bff-extensions.md) — binding rule (extended by Phase 5 task 081 with the Tier 1.5 language).
- [`CLAUDE.md` §10 bullet 6](../../CLAUDE.md) — root governance pointer.
- r2 worked example: [asymmetric-registration-inventory-2026-06-01.md](../../projects/sdap.bff.api-test-suite-repair-r2/baseline/asymmetric-registration-inventory-2026-06-01.md) §5.B (LATENT pairs L1–L5).

---

### Fixture-Config-FIRST Inspection Protocol (Lesson #2)

**Source**: r2 task 025 (RB-T028-07) + r2 task 037 (RB-T028-08). Both ledger entries were initially flagged as "verify subsumed by task 011 cluster fix." Both still failed AFTER task 011 closed. The cluster fix had UNMASKED separate fixture-config gaps, not caused them.

**Why this lives here**: When a test is `Skip`'d under suspicion of a DI / registration root cause, the natural assumption is that fixing the upstream root cause auto-resolves the Skip. r2 evidence shows this assumption fails when the test fixture itself has latent contract gaps that the Skip was hiding:

- **RB-T028-07**: The cluster fix correctly registered `IRagService` and `SearchIndexClient`, but `KnowledgeBaseEndpointsTests` fixture was ALSO missing a `CosmosPersistence:DatabaseName` config key the now-running endpoint needed at request time. The cluster fix **unmasked** the fixture-config gap.
- **RB-T028-08**: The cluster fix correctly resolved the conditional-service problem, but `AuthorizationIntegrationTests` used `TestUserId = "test-user"` (non-GUID literal) which failed GUID-shape claim validation in newly-reachable Auth filters. The fixture's claims state was the contract gap.

**When to apply**: Before declaring a ledger entry "subsumed by" an upstream root-cause repair (cluster fix, kill-switch, refactor). Run this protocol FIRST, even if the upstream change looks like a clean superset.

**The 3-step inspection checklist**:

Before declaring any ledger entry "subsumed by" a cluster fix or upstream root-cause repair, inspect the test fixture's:

1. **Configuration values** — every config key the test or its production code path reads must be present in the fixture's `appsettings.json`, `IConfigurationBuilder` overrides, OR explicit `fixture.Configuration` setup. Walk the production code path from endpoint → service → infrastructure and list every `IConfiguration.GetValue<T>("...")` and `IOptions<T>` consumer. Compare against the fixture's known keys.

2. **Claims / state** — every value bound to a `ClaimsPrincipal`, `TestUserId`, fake auth token, or simulated user identity MUST satisfy the production contract shape. GUIDs must be GUIDs (use `Guid.NewGuid().ToString()`, never literal `"test-user"`). Emails must be valid emails. OIDs must be GUIDs. Anything the production code parses or validates is a contract surface.

3. **Service mocks** — every method the test exercises must have an explicit `.Setup(...)` (Strict mode) OR be tolerated by the `Loose` mock default. After an upstream root-cause repair, methods previously short-circuited by `Skip` may now execute — what was unreachable becomes reachable. Re-verify mock coverage.

**If any of these gaps exist**, file the fixture-config gap as a SEPARATE ledger entry. Do **NOT** collapse it into the upstream cluster fix.

- Use STANDARD rigor (the fix is usually 1–3 lines).
- Cite both ledger entries in the commit body (`RB-T028-07 + RB-T028-08` per NFR-04 convention).
- Update the ledger row "Actual root cause (corrected from r1's hypothesis)" section so future auditors see why the entry didn't collapse.

**Anti-pattern in mental model**: "If a test was Skipped because of a known root cause, and we fix that root cause, the test will pass." This is wrong when the test fixture has multiple latent contract gaps that the Skip was hiding.

**Cross-references**:
- r2 worked examples: [Phase 4 Track E report §2.2](../../projects/sdap.bff.api-test-suite-repair-r2/baseline/phase4-track-e-anti-drift-report-2026-06-01.md) (RB-T028-07 / RB-T028-08 canonical cases).
- r1 sibling-fixture pattern: [`projects/sdap-bff.api-test-suite-repair/notes/lessons-learned.md`](../../projects/sdap-bff.api-test-suite-repair/notes/lessons-learned.md) — the 5 fixture sites sharing 7 missing DI config keys.
- r2 per-fix triple-run convention: project NFR-09 + [`projects/sdap.bff.api-test-suite-repair-r2/baseline/`](../../projects/sdap.bff.api-test-suite-repair-r2/baseline/).

---

### Empirical-Reproduction-FIRST Protocol (Lesson #3)

**Source**: r2 task 010 (RB-T044-01) + r2 task 011 (RB-T028 cluster) + r2 task 012 (RB-T028-02). In **all 3** cases r1's ledger described the symptom accurately, but r1's HYPOTHESIZED FIX was incomplete or wrong:

- **Task 010 (RB-T044-01)**: r1 ledger recommended a 1-line `if (i > fromTurnIndex)` → `if (i < fromTurnIndex)` inversion in `ConversationHistorySanitizer`. r2 hand-trace + reproduction showed that inversion would BREAK the existing `Sanitizer_StripsRetrievalBlocks_PreservesConclusions` test. True fix: matter-pivot-aware semantic, 37% line replacement.
- **Task 011 (RB-T028-03/04/05/06 cluster)**: r1 ledger recommended "conditional endpoint mapping" (Approach 1) OR "register a no-op `INotificationService`" (Approach 2). r2 attempt at Approach 1 surfaced E-01's 5-layer failure cascade. True fix: Null-Object kill-switch pattern across **18** services (not the 4 r1 captured), codified as ADR-032. Both r1 approaches were incomplete.
- **Task 012 (RB-T028-02)**: r1 ledger hypothesized "fixture-text-drift after sibling-project edits." r2 byte-level inspection + temporary Skip removal showed the actual cause was CRLF↔LF whitespace mismatch in `GroundingVerifier.Normalize` semantics — the test was asserting a stricter invariant than production enforced. True fix: 1-line visibility promotion + 16 lines of XML doc + 7 test assertions migrated.

**Why this lives here**: Ledger hypotheses are written without hand-trace + reproduction during the FILE phase (when discovery is hot but root cause may be obscured). When a downstream agent applies the recommended fix without verifying the root cause first, they discover late that the fix is incomplete, wrong, or regresses neighboring tests. This protocol makes empirical reproduction the GATE before fix application.

**When to apply**: Before applying any ledger entry's recommended fix when the fix involves more than a trivial 1-line change. (For 1-line literal changes — e.g., flipping a comparison operator with no production-code touch surface — skip this protocol.)

**The 4-step empirical-reproduction protocol**:

1. **Reproduce the failure locally**. Temporarily remove `Skip = "..."` from the failing test, run it, capture the TRX message verbatim. Compare against the ledger's documented symptom. If they don't match, the ledger is stale or wrong — file a hypothesis-correction note and re-investigate.

2. **Hand-trace the production code path**. Identify the call graph from test entry to the failure site. Verify the recommended fix actually changes the failing assertion's outcome. Use Read on every file in the call chain.

3. **Verify the recommended fix doesn't regress sibling tests**. The same test file's neighboring tests are the first regression risk. Run the whole test file BEFORE applying the fix to capture baseline; re-run AFTER to confirm only the targeted test transitions Skip→Pass.

4. **Run the unit suite Failed-target=0 once with the proposed fix** before opening the PR. `dotnet test tests/unit/Sprk.Bff.Api.Tests/` must report 0 failures.

**If steps 1–4 reveal the ledger's recommended fix is incomplete or wrong**, file a "path-b" decision record:

```
projects/{project}/decisions/D-XX-{ledger-entry}-actual-fix.md
```

The path-b record documents:

- The ledger's original hypothesis (preserved verbatim for audit traceability).
- The empirically-verified actual root cause.
- The corrected fix path with citations to the call graph and the failing assertion.
- 3 lines of cross-reference back to the ledger entry (so the ledger row's "Actual root cause (corrected from r1's hypothesis)" section can link forward).

Then proceed with the corrected fix. Cluster exceptions (per the source project's cluster-exception decision) allow bundling the corrected analysis with the production change.

**Worked examples from r2**:
- [`D-07-insights-layer2-resolution.md`](../../projects/sdap.bff.api-test-suite-repair-r2/decisions/D-07-insights-layer2-resolution.md) — path-b for RB-T028-02 (hypothesis correction).
- [`D-09-nullobject-design.md`](../../projects/sdap.bff.api-test-suite-repair-r2/decisions/D-09-nullobject-design.md) — per-service Null-Object design (path-b for RB-T028 cluster).
- [`baseline/per-fix-triple-run-rb-t028-02-2026-06-01.md`](../../projects/sdap.bff.api-test-suite-repair-r2/baseline/per-fix-triple-run-rb-t028-02-2026-06-01.md) — empirical reproduction evidence.

**Cross-references**:
- [Phase 4 Track E report §2.3](../../projects/sdap.bff.api-test-suite-repair-r2/baseline/phase4-track-e-anti-drift-report-2026-06-01.md) — full Lesson #3 statement with 3 r2 cases.
- [Phase 4 Track E report §2.4](../../projects/sdap.bff.api-test-suite-repair-r2/baseline/phase4-track-e-anti-drift-report-2026-06-01.md) — discovery-during-execution vs prevention-at-design synthesis.

---

### Deterministic Test Data: TestClock + IGuidProvider Pattern (FR-13)

**Source**: r2 Phase 4 Track C PoC ([phase4-track-c-testclock-poc-2026-06-01.md](../../projects/sdap.bff.api-test-suite-repair-r2/baseline/phase4-track-c-testclock-poc-2026-06-01.md)). Pilot-grade per design decision D-04; ONE consuming class (`PortfolioService`) converted in r2 and the abstractions shipped greenfield. Generalization to other consumers is r3 / steady-state scope.

**When to use**: NEW BFF code (Phase 5 forward) that calls `DateTimeOffset.UtcNow`, `DateTime.UtcNow`, or `Guid.NewGuid()` directly in production paths where tests need to assert exact timestamps or IDs. Existing code is NOT rewritten preemptively — rollout follows the wave plan in §5 of the Track C report.

**Pattern**:

1. **Time seam** — use `System.TimeProvider` (BCL, .NET 8+). Do NOT introduce a custom `IClock`, `ISystemClock`, or sibling interface. `TimeProvider` is abstract (BCL provides `TimeProvider.System`), needs no NuGet package, and matches the existing precedent in `tests/unit/Sprk.Bff.Api.Tests/Services/Insights/Precedents/PrecedentProjectionSyncTests.cs` (which already subclasses `TimeProvider` with a fixed `GetUtcNow()`).

2. **Identity seam** — use a minimal custom `IGuidProvider` interface (no BCL equivalent of `TimeProvider` for `Guid.NewGuid()`):

   ```csharp
   public interface IGuidProvider { Guid NewGuid(); }

   public sealed class DefaultGuidProvider : IGuidProvider {
       public Guid NewGuid() => Guid.NewGuid();
   }
   ```

   This is an ADR-010 "allowed seam" (single-impl + genuine test-seam requirement; no BCL alternative).

3. **DI registration** — in the feature module (NOT inline in `Program.cs`):

   ```csharp
   services.TryAddSingleton<TimeProvider>(TimeProvider.System);
   services.TryAddSingleton<IGuidProvider, DefaultGuidProvider>();
   ```

   Use `TryAddSingleton` (not `AddSingleton`) so other feature modules can pre-register without conflict.

4. **Production consumer** — inject the seam via constructor, default to the platform implementation so existing call sites stay backward-compatible:

   ```csharp
   public PortfolioService(
       IDistributedCache cache,
       IGenericEntityService entities,
       ILogger<PortfolioService> logger,
       TimeProvider? timeProvider = null)  // ← optional; defaults to TimeProvider.System
   {
       _timeProvider = timeProvider ?? TimeProvider.System;
       ...
   }

   // Replace direct call:
   //   CachedAt: DateTimeOffset.UtcNow
   // With:
       CachedAt: _timeProvider.GetUtcNow()
   ```

5. **Test-side helpers** — inline `private sealed class` at the bottom of the test file (no shared assembly until 2+ consumers exist; promote then per the Wave 2 plan in Track C §5):

   ```csharp
   private sealed class FixedTimeProvider : TimeProvider {
       private readonly DateTimeOffset _utcNow;
       public FixedTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow;
       public override DateTimeOffset GetUtcNow() => _utcNow;
   }

   private sealed class FakeGuidProvider : IGuidProvider {
       private readonly Queue<Guid> _seeds;
       public FakeGuidProvider(params Guid[] seeds) => _seeds = new(seeds);
       public Guid NewGuid() => _seeds.Count > 0
           ? _seeds.Dequeue()
           : throw new InvalidOperationException("FakeGuidProvider exhausted — add more seeds to the test.");
   }
   ```

   The `FakeGuidProvider` throws on exhaustion (rather than degrading to `Guid.Empty`) so missing seeds surface as a failed test, not a silent zero-Guid assertion.

**Canonical example in production code**:
- [`src/server/api/Sprk.Bff.Api/Services/Workspace/PortfolioService.cs`](../../src/server/api/Sprk.Bff.Api/Services/Workspace/PortfolioService.cs) — adopts `TimeProvider` for 2 timestamp seams (`CachedAt`, `Timestamp`).
- [`src/server/api/Sprk.Bff.Api/Services/Workspace/IGuidProvider.cs`](../../src/server/api/Sprk.Bff.Api/Services/Workspace/IGuidProvider.cs) — the seam definition with XML docs citing ADR-010 allowed-seam pattern.
- [`src/server/api/Sprk.Bff.Api/Infrastructure/DI/WorkspaceModule.cs`](../../src/server/api/Sprk.Bff.Api/Infrastructure/DI/WorkspaceModule.cs) — DI registration (the `TryAdd` discipline).
- [`tests/unit/Sprk.Bff.Api.Tests/Services/Workspace/PortfolioServiceTests.cs`](../../tests/unit/Sprk.Bff.Api.Tests/Services/Workspace/PortfolioServiceTests.cs) — 5-test PoC including both inline helpers.

**Rollout to existing code**: r3 / steady-state scope. The canonical wave plan (Track C §5) is:

- **Wave 1** — same-module non-determinisms in `Services/Workspace/` (`MatterPreFillService`, `ProjectPreFillService`, `BriefingService`, `WorkspaceAiService`, `TodoGenerationService`).
- **Wave 2** — promote `FixedTimeProvider` + `FakeGuidProvider` to a shared `tests/unit/Sprk.Bff.Api.Tests/TestUtilities/Determinism/` namespace once 2+ test classes adopt the pattern. Evaluate `Microsoft.Extensions.TimeProvider.Testing` NuGet at this point (justify per `bff-extensions.md` §B if adopted).
- **Wave 3** — cross-module generalization across `Services/Ai/`, `Services/Insights/`, `Services/Jobs/Handlers/`. If `IGuidProvider` migrates beyond Workspace, promote it to `Spaarke.Core`.

**Pattern applies preemptively to NEW code from Phase 5 forward**. Do not rewrite existing direct `*UtcNow` / `Guid.NewGuid()` call sites until they are explicitly in scope for a determinism investment.

**Cross-references**:
- [Phase 4 Track C PoC report](../../projects/sdap.bff.api-test-suite-repair-r2/baseline/phase4-track-c-testclock-poc-2026-06-01.md) — full PoC findings + ADR compliance audit + r3 wave plan.
- [`.claude/adr/ADR-010-di-minimalism.md`](../../.claude/adr/ADR-010-di-minimalism.md) — allowed-seam pattern justification.
- [`.claude/constraints/bff-extensions.md` § A/§ B/§ F](../../.claude/constraints/bff-extensions.md) — placement + package + test-update obligations satisfied by the PoC.
- spec FR-13 + design.md §5.5 Track C — original design intent in `projects/sdap.bff.api-test-suite-repair-r2/`.

---

## Complete Quality Flow

### Task-Level Flow (Every Task)

```
┌─────────────────────────────────────────────────────────────────┐
│                    TASK EXECUTION FLOW                          │
└─────────────────────────────────────────────────────────────────┘

Steps 1-8: Implementation
  │ Claude writes code, builds, runs tests
  │ Updates current-task.md with progress
  ▼
Step 9: Verify Acceptance Criteria
  │ Check task requirements met
  ▼
Step 9.5: Quality Gates [AUTOMATED]
  │
  ├─► code-review ─────────────────────────────────────────────┐
  │     • Security checks                                       │
  │     • Performance checks                                    │
  │     • Style checks                                          │
  │                                                             │
  │     IF critical issues → MUST FIX ──────────────────────►──┤
  │     IF warnings → 👤 "Fix now or proceed?" ─────────────►──┤
  │                                                             │
  ├─► adr-check ───────────────────────────────────────────────┤
  │     • ADR compliance validation                             │
  │                                                             │
  │     IF violations → MUST FIX ───────────────────────────►──┤
  │                                                             │
  └─► lint (npm/dotnet) ───────────────────────────────────────┤
        • TypeScript: ESLint                                    │
        • C#: Roslyn analyzers                                  │
                                                                │
        IF errors → MUST FIX ───────────────────────────────►──┘
  │
  ▼
Step 9.7: UI Testing [PROMPTED - PCF/Frontend only]
  │
  │ 👤 "Run browser-based testing? [Y/n]"
  │
  ├─► IF yes:
  │     • Claude opens browser
  │     • 👤 User logs in if prompted
  │     • Claude runs tests automatically
  │     • Reports results
  │
  └─► IF no:
        • Reason documented
        • Continue to completion
  │
  ▼
Step 10: Task Complete
  │ Update task status
  │ Update TASK-INDEX.md
  ▼
Step 10.6: Conflict Sync Check
  │ Check for master updates
  │ Recommend rebase if needed
  ▼
Step 11: Transition to Next Task
```

### Project-Level Flow (Project Wrap-up)

```
┌─────────────────────────────────────────────────────────────────┐
│                  PROJECT WRAP-UP (Task 090)                     │
└─────────────────────────────────────────────────────────────────┘

Step 1: Final Quality Gates
  │
  ├─► /code-review on entire project
  │     • All project files reviewed
  │     • Critical issues must be fixed
  │
  └─► /adr-check on entire project
        • Full ADR compliance validation
  │
  ▼
Step 2: Repository Cleanup
  │
  ├─► /repo-cleanup projects/{name}
  │     • Identifies ephemeral files
  │     • Generates cleanup report
  │
  └─► 👤 User reviews and approves
        • Approve file deletions
        • Archive handoffs
  │
  ▼
Steps 3-6: Documentation Updates
  │
  ├─► Update README.md
  │     • Status: Complete
  │     • Progress: 100%
  │
  ├─► Update plan.md
  │     • All milestones ✅
  │
  └─► Create lessons-learned.md (if notable)
  │
  ▼
Step 7: Final Verification
  │
  ├─► All tasks completed in TASK-INDEX.md
  ├─► No critical code-review issues
  └─► Repository cleanup completed
  │
  ▼
Project Complete ✅
```

---

## Skill Reference

### Quality Skills Summary

| Skill | Trigger | Auto/Manual | When |
|-------|---------|-------------|------|
| **code-review** | Step 9.5, `/code-review` | Automated | After implementation |
| **adr-check** | Step 9.5, `/adr-check` | Automated | After implementation |
| **ui-test** | Step 9.7, `/ui-test` | User confirms | After deployment |
| **repo-cleanup** | Task 090, `/repo-cleanup` | User approves | Project end |

### Related Skills

| Skill | Role in Quality |
|-------|-----------------|
| **dataverse-deploy** | Deploys PCF before UI testing |
| **push-to-github** | Runs code-review/adr-check pre-commit |
| **task-execute** | Orchestrates all quality gates |
| **task-create** | Includes wrap-up task template |

### Slash Commands Quick Reference

```bash
# Code quality
/code-review              # Review changed files
/adr-check               # Check ADR compliance

# UI testing (requires --chrome)
/ui-test                 # Run browser tests
/chrome                  # Check Chrome connection

# Repository cleanup
/repo-cleanup            # Full repo audit
/repo-cleanup projects/X # Project-specific cleanup
```

---

## Best Practices

### For Code Review

1. **Fix critical issues immediately** - They block completion
2. **Address warnings before PR** - Avoid accumulating debt
3. **Document skipped suggestions** - Explain why in task notes

**Per-PR reviewer checklist:**

- [ ] Verify test-update obligation per [`.claude/constraints/bff-extensions.md`](../../.claude/constraints/bff-extensions.md).

### For UI Testing

1. **Start Claude with `--chrome`** when working on PCF/frontend
2. **Define tests in task POML** for specific, repeatable tests
3. **Include dark mode testing** for all Fluent UI components

### For Repository Cleanup

1. **Run at project end** - Not during active development
2. **Review before approving** - Check nothing important is flagged
3. **Archive handoffs** - Don't delete, move to `.archive/`

### For Parallel Sessions

1. **Run quality gates per-task** - Don't batch
2. **Rebase before PR ready** - Avoid merge conflicts
3. **Sequential merge** - One PR at a time

---

## Troubleshooting

| Issue | Cause | Solution |
|-------|-------|----------|
| Code review not running | Not in task-execute | Run `/code-review` manually |
| UI test skipped automatically | No pcf/frontend tags | Add tags to task or run `/ui-test` |
| Chrome not connected | Missing flag | Start with `claude --chrome` |
| Login keeps timing out | Session expired | Re-authenticate, continue |
| ADR check finds false positive | Outdated pattern | Update `.claude/adr/` files |
| Cleanup flagging needed files | Wrong scope | Use project-specific path |

---

## Summary

**Quality is built into every task through automated gates:**

1. **Step 9.5** - Automated code-review, adr-check, lint (mandatory)
2. **Step 9.7** - UI testing with user confirmation (PCF/frontend)
3. **Task 090** - Repo cleanup with user approval (project end)

**Human decisions are at checkpoints, not execution:**
- Fix warnings now vs later
- Start UI testing
- Approve file deletions

**Start Claude Code with `--chrome` for UI testing:**
```bash
claude --chrome
```

---

## Related Documentation

- [CI/CD Workflow Guide](ci-cd-workflow.md) - GitHub Actions, commits, PRs, deployments
- Code Quality Onboarding Guide - **Future:** Quick-start guide for new developers (task 042)
- [Parallel Claude Code Sessions](parallel-claude-sessions.md) - Multi-session workflow
- [Context Recovery Procedure](context-recovery.md) - Resuming work
- [code-review Skill](../../.claude/skills/code-review/SKILL.md) - Full skill documentation
- [ui-test Skill](../../.claude/skills/ui-test/SKILL.md) - Browser testing details
- [repo-cleanup Skill](../../.claude/skills/repo-cleanup/SKILL.md) - Cleanup procedures
- [ci-cd Skill](../../.claude/skills/ci-cd/SKILL.md) - CI/CD pipeline management
- [ADR-032 — BFF Null-Object Kill-Switch Pattern](../../.claude/adr/ADR-032-bff-nullobject-kill-switch.md) — referenced by the Asymmetric-Registration Pre-Commit Check section
- [`.claude/constraints/bff-extensions.md`](../../.claude/constraints/bff-extensions.md) — binding test-update + placement governance for `Sprk.Bff.Api/`
- [Phase 4 Track E — Anti-drift effectiveness report](../../projects/sdap.bff.api-test-suite-repair-r2/baseline/phase4-track-e-anti-drift-report-2026-06-01.md) — evidence base for Lessons #1 / #2 / #3
- [Phase 4 Track C — TestClock + seeded-Guid PoC findings](../../projects/sdap.bff.api-test-suite-repair-r2/baseline/phase4-track-c-testclock-poc-2026-06-01.md) — evidence base for FR-13 pattern section

---

*Last updated: 2026-06-01 (r2 task 080 — added BFF test suite repair lessons + TestClock pattern)*
