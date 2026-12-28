---
description: Dataverse solution export and import, web resources, PAC authentication and scoped publishing. Not for PCF controls (use pcf-deploy)
tags: [deploy, dataverse, power-platform, pac-cli, solutions]
techStack: [dataverse, power-platform]
appliesTo: ["**/Solutions/**", "deploy to dataverse", "solution import", "solution export"]
alwaysApply: false
exemplar: none-too-volatile
last-reviewed: 2026-11-03
---

# Dataverse Deploy

> **Category**: Operations
> **Last Reviewed**: 2026-11-03
> **Reviewed By**: ai-procedure-quality-r1 (Phase 2b Wave 2b-A — **hub #2 with 269 refs; additive-only refinement**)

---

> **Never publish tenant-wide (owner decision D-83).** Publishing every customization in the environment also publishes other people's unpublished work, so no deploy may use the all-customizations publish action, the solution-wide publish commands of `pac`, or the publish-after-import flag of `pac solution import` (the exact banned forms are listed in `tests/scripts/Publish-SolutionComponents.Tests.ps1`). Import with `scripts/Import-SolutionScoped.ps1` (import without publish, then `PublishXml` of exactly the solution's components). `PublishXml` accepts entities, web resources, option sets, site maps, dashboards and app modules. A PCF control's new build is served only after its bundle web resources are published (the script does this). If a component type cannot be published through `PublishXml`, STOP and ask the owner; never fall back to a tenant-wide publish. CI (`scoped-publish-lint`) fails a PR that reintroduces one.

## PCF controls are not deployed with this skill

Building, packing and deploying a PCF control has one procedure: the [`pcf-deploy`](../pcf-deploy/SKILL.md) skill. This skill holds no PCF steps. If a task deploys a PCF control, stop here and use `/pcf-deploy`.

---

## Purpose

Dataverse operations that are not a PCF deploy: PAC authentication, solution export and import, web resources, scoped publishing, and import troubleshooting.

## Rules

| Rule | How |
|------|-----|
| Unmanaged only | Never export or pack as managed unless the owner asks |
| Spaarke publisher | `Spaarke` (`sprk_`); never create a publisher |
| Scoped import | `scripts/Import-SolutionScoped.ps1`; never a tenant-wide publish (D-83, above) |
| Verify | After an import, read the solution version back (`pac solution list`); for schema changes use Step 5.1 below |

---

## Verify schema after an import

If the deployed solution included entity/attribute changes, verify the schema was applied:

```
USE MCP tools to confirm deployment:
  mcp__dataverse__describe_table(tablename="sprk_{entity}")

CHECK:
  - New columns appear in schema output
  - Column types match expectations
  - Lookup relationships point to correct tables

REPORT:
  "✅ Post-deployment schema verification:
   - sprk_{entity}: {N} columns confirmed
   - New fields: {list} ✓"
```

This catches cases where `pac solution import` succeeds but schema changes are silently dropped (e.g., managed layer conflicts, missing dependencies).



---

## Prerequisites Check

Before ANY deployment operation:

```bash
# 1. Check PAC CLI is installed
pac --version

# 2. Check authentication status
pac auth list

# 3. Verify active connection points to correct environment
# Look for: Active = *, Environment URL matches expected target
```

### Expected Output
```
Index Active Kind      Name         Cloud  Type Environment   Environment Url
[1]          UNIVERSAL      dev          Public User HIPC DEV 2    https://hipc-dev-2.crm.dynamics.com/
[2]   *      UNIVERSAL      prod         Public User SPAARKE DEV 1 https://spaarkedev1.crm.dynamics.com/
```

### If No Active Auth
```bash
# Create new authentication
pac auth create --environment "https://YOUR-ENV.crm.dynamics.com"

# Or select existing profile
pac auth select --index 1
```

---

## Additional Scenarios

### Scenario 2: Solution Export

**Use when**: Backing up or extracting a solution for modification.

```bash
# List available solutions
pac solution list

# Export unmanaged solution (ALWAYS use unmanaged)
pac solution export --name "{SolutionName}" --path "./{SolutionName}.zip" --managed false
```

> **⚠️ NEVER export as managed** unless the user explicitly requests it. Managed solutions have caused issues in past projects.

---

### Scenario 3: Solution Import

**Use when**: Deploying a solution package to an environment.

```bash
# Import, then publish only the imported components (the script already passes --force-overwrite)
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl <url> -ZipPath "./{SolutionName}.zip" -SolutionUniqueName {SolutionName}
```

#### Post-Import Verification

```bash
# Check solution was imported
pac solution list | grep -i "{SolutionName}"

# The script reads web resources and app modules back and fails if any is still unpublished.
# To see what would be published without importing:
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl <url> -SolutionUniqueName {SolutionName} -PlanOnly
```

---

### Scenario 4: Web Resource Deployment

**Use when**: Deploying JavaScript, CSS, or image files.

Include web resources in a solution and use Scenario 3.

```bash
# Export solution containing web resources
pac solution export --name "SpaarkeCore" --path "./SpaarkeCore.zip" --managed false

# Extract, modify, repack, import
unzip SpaarkeCore.zip -d SpaarkeCore_extracted
# ... modify files in WebResources folder ...
pac solution pack --zipfile SpaarkeCore_modified.zip --folder SpaarkeCore_extracted
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl <url> -ZipPath SpaarkeCore_modified.zip -SolutionUniqueName SpaarkeCore
```

---

### Scenario 5: Publish Customizations

**Use when**: a change was made outside a solution import (a Web API PATCH of a web resource, view, form or entity). Publish only that component: `POST /api/data/v9.2/PublishXml` with `{ParameterXml}` built by `New-PublishParameterXml` in `scripts/lib/Publish-SolutionComponents.ps1` (for example `-WebResources <id>` or `-Entities sprk_event`). **Entity publishes are entity-wide:** `PublishXml` has no per-view or per-form element, so publishing an entity also publishes every pending view and form of that entity. The script STOPS before any import or publish when that would also publish someone else's pending change (D-103); see "Pending collateral" below. Never a tenant-wide publish.

### Workflows, resume, read-back and the probe method (task 130)

**A solution that contains a workflow or cloud flow (component type 29).** The scoped import refuses it by default: the `RetrieveUnpublished` probe answers "record does not exist" (error 0x80040217) for workflows, so the function is bound to the table and a draft layer cannot be ruled out, and a workflow is activated by the import, not by `PublishXml`. When the solution really contains one, run the import with `-AllowWorkflows`:
`pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl <url> -ZipPath <zip> -SolutionUniqueName <name> -AllowWorkflows`
This adds `--activate-plugins` to the pac import (pac's help: "Activate plug-ins and workflows on the solution"), publishes the rest as usual, and afterwards reads `workflows(id).statecode` for every workflow in the solution; it fails unless each is 1 (Activated).

**If a publish request fails part-way.** The error prints the resume command; run it, it does not re-import:
`pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl <url> -SolutionUniqueName <name> -PublishOnly`
Requests go out in this order so nothing goes live before what it uses: option sets and web resources, entities, the application ribbon, site maps and dashboards, app modules last. Components a caller published outside the solution are listed in the failure and carried by the resume command (`-ExtraWebResources` / `-ExtraEntities`).

**Read-back and its known limit.** After every request the script compares web resources, app modules, app settings, site maps, dashboards and (for each published entity) system forms, saved queries and charts with their unpublished copies. Option sets and the application ribbon have no read-back surface: check them by effect.

**Probe method (why a type is on the no-publish list).** Call `<set>(<fake id>)/Microsoft.Dynamics.CRM.RetrieveUnpublished()`. Only error code 0x80060888 ("Resource not found for the segment") proves the table is not bound to the unpublished-layer function. Error 0x80040217 ("... Does Not Exist") means the function is bound and only the record is missing, so the table has a draft layer.

### Pending collateral stops the publish (D-103)

Publishing an entity also publishes every pending (unpublished) view, form and chart of that entity, and publishing an app setting publishes its whole parent app. If that would publish someone else's pending change, `scripts/Import-SolutionScoped.ps1` STOPS before `pac solution import` and before any `PublishXml`, lists each entity or app and each pending component, and prints the exact re-run command with the opt-in flag `-AllowPendingCollateral`. **Do not add the flag unless the owner has said publishing those items is intended.** With the flag the script warns, lists and continues. `-PublishOnly` applies the same rule, and the resume command carries the flag only if the original run had it. The solution's own items (including every subcomponent of an entity included with all its subcomponents) and parent apps that are part of the solution are not collateral.

---

## Conventions

### Publisher

**Always use `Spaarke` publisher with prefix `sprk_`** - NEVER create a new publisher.

| Setting | Value |
|---------|-------|
| Unique Name | `Spaarke` |
| Prefix | `sprk` |
| Option Value Prefix | `65949` |

**Naming examples:**
- PCF controls: `sprk_Spaarke.Controls.{ControlName}`
- Web resources: `sprk_FileName.js`
- Entities: `sprk_entityname`
- Fields: `sprk_fieldname`

### Working Directories

| Component Type | Directory |
|----------------|-----------|
| PCF Controls | `src/client/pcf/{ControlName}` |
| Web Resources JS | `src/client/webresources/js/` |
| Ribbon XML | `infrastructure/dataverse/ribbon/` |
| Solutions | `infrastructure/dataverse/solutions/` |

---

## Error Handling

| Error | Cause | Solution |
|-------|-------|----------|
| `No active authentication profile` | Not logged in | Run `pac auth create --environment "URL"` |
| `NU1008: Projects that use central package version management` | A worktree branched before 2026-11-10 still has `Directory.Packages.props` (removed from master then) | Rename it aside for the PAC command, or merge master |
| `Unable to remove directory "obj\Debug\Metadata"` | File lock during cleanup | **Harmless** - import the packed solution directly |
| `Solution not found` | Wrong solution name | Run `pac solution list` to find exact name |
| `Publisher not found` | Wrong publisher prefix | Use `--publisher-prefix sprk` |
| `Import failed: Dependency not found` | Missing dependent solution | Import dependencies first |

## Quick Reference Commands

```bash
# Authentication
pac auth list                           # Show all auth profiles
pac auth create --environment "URL"     # Create new profile
pac auth select --index N               # Switch profile

# Solutions
pac solution list                       # List all solutions
pac solution export --name X --path Y   # Export solution (add --managed false)
pac solution import --path Y            # Import solution
# no tenant-wide publish: use scripts/Import-SolutionScoped.ps1


# Troubleshooting
pac org who                             # Show current org info
pac solution check --path Y             # Validate solution before import
```

---

## Related Skills

- `ribbon-edit` - Ribbon customizations use solution export/import workflow
- `spaarke-conventions` - Naming conventions for all Dataverse components
- `adr-aware` - ADR-006 governs PCF control patterns, ADR-022 governs React version
- `ci-cd` - CI/CD pipeline status and automated deployment workflows

---

## CI/CD Integration

### No Plugin Deployment (ADR-002, 2026-09-25)

Spaarke ships **no Dataverse plugins**, so there is no plugin deployment — manual or automated. (A `deploy-staging.yml` / `deploy-plugins` job and a `Spaarke.Plugins.dll` were previously documented here; neither ever existed.) Do not run `pac plugin push` or register plugin steps against Spaarke environments. The only permitted Dataverse step registrations are **no-code service-endpoint/webhook steps** used as async change signals (ADR-002 WP-5) — see [`docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md`](../../../docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md).

### When to Use This Skill

| Scenario | Use |
|----------|-----|
| PCF control build, pack or deploy | `pcf-deploy` (not this skill) |
| Solution export or import, web resources, scoped publish | This skill |
| Code page web resources | `code-page-deploy` |
| Ribbon changes | `ribbon-edit` |

## Related ADRs

| ADR | Relevance |
|-----|-----------|
| [ADR-006](../../adr/ADR-006-pcf-over-webresources.md) | PCF over legacy webresources |
| [ADR-022](../../adr/ADR-022-pcf-platform-libraries.md) | React 16 compatibility (CRITICAL) |
| [ADR-021](../../adr/ADR-021-fluent-design-system.md) | Fluent UI v9 design system |

---

## Resources

| Resource | Purpose |
|----------|---------|
| [`pcf-deploy`](../pcf-deploy/SKILL.md) | The only PCF build and deploy procedure |

---

## Failure Modes & Recovery

| Failure | Cause | Prevention / Recovery |
|---|---|---|
| Solution import fails with "missing dependency" | Required entity/option set not yet in the target environment | Run `pac solution check --solution-zip <path>` BEFORE import. Resolve dependencies upstream first. |
| Web resource import succeeds but resource doesn't appear in form | Cache or publish step missing | Publish the web resource only: re-run `scripts/Import-SolutionScoped.ps1`, or POST `PublishXml` with `<webresources>` for it. Never the maker portal's all-customizations publish button. Refresh browser. |
