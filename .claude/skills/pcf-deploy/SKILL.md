---
description: The only procedure to build, pack and deploy a PCF control to Dataverse - version bump, build:prod, copy, pack.ps1, scoped solution import, verify
tags: [deploy, pcf, dataverse, power-platform, solution]
techStack: [pcf-framework, typescript, react, dataverse]
appliesTo: ["**/pcf/**", "deploy pcf", "build and deploy pcf", "pcf solution import"]
alwaysApply: false
exemplar: src/client/pcf/SemanticSearchControl/
last-reviewed: 2026-11-03
---

# PCF Deploy

> **Category**: Operations (Tier 3)
> **Last Reviewed**: 2026-11-03
> **Reviewed By**: ai-procedure-quality-r1 (Phase 2b Wave 2d — fixed 2 broken ADR file paths; added FAILURE-MODES.md#AP-1 cross-reference; `leave-alone-justified` on body length per dereferencing-reliability concern)
> **This is the only procedure for building, packing and deploying a PCF control.** No other skill or guide holds PCF deploy steps. Reference material (manifest and solution-file requirements, the `pack.ps1` template, platform libraries, build errors): [`docs/guides/PCF-DEPLOYMENT-GUIDE.md`](../../../docs/guides/PCF-DEPLOYMENT-GUIDE.md).

---

## Purpose

Build, version-bump, pack, and deploy a PCF control to Dataverse via solution ZIP import. This skill is **PCF-specific** — for other Dataverse operations (web resources, solution export), see `dataverse-deploy`.

**When to Use**:
- "deploy pcf", "build and deploy pcf control"
- "pack pcf solution", "pcf solution import"
- Task tags include `pcf` + `deploy`
- After making changes to PCF source code that need to be deployed

**When NOT to Use**:
- Deploying web resources → Use Dataverse UI directly or `dataverse-deploy`
- Solutions / web resources → Use `dataverse-deploy` (Spaarke ships no plugins — ADR-002)
- Deploying Azure infrastructure → Use `azure-deploy`
- **Authoring/modifying the PCF's React component code** → Use `fluent-v9-component` FIRST. This skill is for build+pack+deploy mechanics, not component design.

**Related companion patterns (read BEFORE editing the manifest or component code)**:
- [`.claude/patterns/pcf/fluent-v9-modern-theming.md`](../../patterns/pcf/fluent-v9-modern-theming.md) — `<platform-library>` manifest declarations, the 4 theming approaches, when to use `virtual` vs bundled.
- [`.claude/patterns/pcf/fluent-v9-canvas-vs-mda-disabled.md`](../../patterns/pcf/fluent-v9-canvas-vs-mda-disabled.md) — required if the PCF ships to both Canvas + MDA.
- [`.claude/patterns/pcf/theme-management.md`](../../patterns/pcf/theme-management.md) — existing Spaarke dark-mode wiring.

---

## Critical Rules

### PCF Solution = PCF Control ONLY

A PCF deployment solution contains **ONLY the PCF control**. Nothing else.

- ❌ **NEVER** add web resources (`.js`, `.html`) to a PCF solution
- ❌ **NEVER** add `<WebResources>` to `customizations.xml`
- ❌ **NEVER** add type `61` (WebResource) to `<RootComponents>`
- ❌ **NEVER** use placeholder GUIDs for web resource IDs
- ✅ **ONLY** type `66` (CustomControl) belongs in `<RootComponents>`

**Why**: Web resources require real Dataverse GUIDs. Placeholder GUIDs cause: `"component sprk_xyz.js of type 61 is not declared in the solution file as a root component"`.

### ZIP Entry Names MUST Be Lowercase

The XML files on disk can use any casing (`Solution.xml`, `Customizations.xml`), but **ZIP entry names MUST be lowercase**:

| ZIP Entry Name (REQUIRED) | Disk File Name (any casing OK) |
|---------------------------|-------------------------------|
| `solution.xml` | `Solution.xml` or `solution.xml` |
| `customizations.xml` | `Customizations.xml` or `customizations.xml` |
| `[Content_Types].xml` | `[Content_Types].xml` |

**The `pack.ps1` script handles this mapping.** The entry name string parameter in `CreateEntryFromFile` controls what appears in the ZIP.

### Version Bump: Every Location

Every deployment increments the version in these places (find each with a search for the current version string, e.g. `git grep -n "1.4.2" -- src/client/pcf/{Folder}`):

| # | File | What to Update |
|---|------|----------------|
| 1 | `control/ControlManifest.Input.xml` | `version="X.Y.Z"` attribute + description `(vX.Y.Z)` |
| 2 | The source file that renders the version footer (its place differs per control; Custom Page controls use a `CONTROL_VERSION` constant in `index.ts`) | Footer text `vX.Y.Z • Built YYYY-MM-DD` |
| 3 | `Solution/solution.xml` (or `src/Other/Solution.xml`) | `<Version>X.Y.Z</Version>` |
| 4 | `Solution/Controls/.../ControlManifest.xml` | Nothing by hand: Step 3 overwrites it with the build output. Never edit it |
| 5 | `Solution/pack.ps1` | `$version = "X.Y.Z"` (CommunicationConversationPanel and SpeDocumentViewer read it from `solution.xml`: nothing to change there) |

**If you forget #1 (ControlManifest.Input.xml), Dataverse silently keeps the old control.**

### Async Init in ReactControl — Auth Must Live in the Component (CRITICAL — per [ADR-028](../../adr/ADR-028-spaarke-auth-architecture.md))

For `ComponentFramework.ReactControl` (virtual controls), `notifyOutputChanged()` does **NOT** reliably trigger `updateView()`. If the control has no two-way bound field, the framework may ignore the call entirely.

**Rule**: Any async initialization (auth, config fetching) that needs to trigger a re-render MUST use `useState` + `useEffect` inside the React component — NOT the PCF class `init()`. Use the v2 contract from `@spaarke/auth`.

```typescript
// ✅ CORRECT — Spaarke Auth v2 contract in React component useEffect
import { initAuth, useAuth, authenticatedFetch } from '@spaarke/auth';

const [isAuthInitialized, setIsAuthInitialized] = useState(false);
useEffect(() => {
  initAuth({ clientId, tenantId, bffBaseUrl, bffApiScope })
    .then(() => setIsAuthInitialized(true));
}, []);
// Inside components: const { getAccessToken } = useAuth();
// For BFF calls: await authenticatedFetch('/api/...', { method: 'POST', body: ... })

// ❌ WRONG — instantiating PublicClientApplication directly
// new PublicClientApplication({...})  // bypasses @spaarke/auth singleton (INV-7)

// ❌ WRONG — auth in PCF class, triggers notifyOutputChanged()
// this._authInitialized = true;
// this.notifyOutputChanged(); // ← updateView() is NOT called for read-only ReactControl

// ❌ WRONG — passing accessToken as a typed prop (function-based contract retired this)
// <MyComponent accessToken={token} />  // use authenticatedFetch instead
```

**Full pattern**: See `.claude/patterns/pcf/control-initialization.md` § "Async Initialization" + `.claude/patterns/auth/spaarke-sso-binding.md` (INV-1..INV-8) + `.claude/adr/ADR-028-spaarke-auth-architecture.md`
**Canonical implementations**: `SemanticSearchControl.tsx`, `DocumentRelationshipViewer.tsx`, `RelatedDocumentCount.tsx`
**No pre-v2 holdouts remain**: `UniversalQuickCreate`, the last PCF with its own local `MsalAuthProvider.ts`, was deleted 2026-06-22 (`pcf-orphan-cleanup-r1`). Do NOT recreate a local MSAL provider in a PCF.

---

### Shared Library Dependency (CRITICAL)

**If the PCF imports from `@spaarke/ui-components/dist/...`, you MUST compile the shared library BEFORE the PCF build.** The PCF webpack bundles pre-compiled JS from the shared lib's `dist/` folder — NOT the `.tsx` source files. If `dist/` is stale, the PCF bundle will contain OLD code regardless of how many times you rebuild.

**Automated guard (added 2026-07-07, `spaarke-matter-ui-enhancement-r1`)**: the PCFs that import deep `dist/*` subpaths (`RecordHeader`, `RegardingResolver`, `RelatedDocumentCount`, `AssociationResolver`, `ScopeConfigEditor`, `DocumentRelationshipViewer`, `SemanticSearchControl`, `VisualHost`) each wire `src/client/shared/Spaarke.UI.Components/scripts/ensure-dist-fresh.js` as a `prebuild`/`prebuild:prod` npm script. It compares the newest `src/` mtime against the newest `dist/` mtime and rebuilds automatically (via `npm run build` in the shared lib) if stale — no-op when fresh. This closes the gap that let `dist/` sit ~4 weeks stale in production (missing the entire `RecordHeader` component) before it was caught. The manual Step 0 below is now a fallback for PCFs NOT yet on this convention, or for direct `tsc` invocation when you only want to compile specific changed files. **Any NEW PCF added to this deep-import list MUST add the same `prebuild`/`prebuild:prod` wiring** (see any of the 9 `package.json`s above for the exact line).

**Step 0 (fallback/manual) — Compile shared lib `dist/`:**

```bash
cd src/client/shared/Spaarke.UI.Components

# Full build (if it succeeds):
npm run build

# If full build fails due to pre-existing errors in unrelated files,
# compile ONLY the changed files with relaxed checks:
npx tsc \
  --target ES2020 --module ESNext --jsx react \
  --declaration --declarationMap --sourceMap \
  --outDir ./dist --rootDir ./src \
  --esModuleInterop --skipLibCheck \
  --moduleResolution node --resolveJsonModule \
  --isolatedModules --allowSyntheticDefaultImports \
  --strict false \
  src/components/YourChangedComponent/YourChangedComponent.tsx \
  src/components/AnotherChanged/AnotherChanged.tsx
```

**Verify dist/ is fresh** (timestamps must be NEWER than source edits):
```bash
stat -c '%y' dist/components/YourChangedComponent/YourChangedComponent.js
stat -c '%y' src/components/YourChangedComponent/YourChangedComponent.tsx
```

**If you skip this step, changes to shared components will NOT appear in the deployed PCF.**

### Other MUST/NEVER Rules

- ✅ **MUST** compile shared lib `dist/` before PCF build if shared components were modified
- ✅ **MUST** rebuild fresh every deployment (`npm run build:prod`, via `scripts/Invoke-PcfBuildProd.ps1`)
- ✅ **MUST** confirm the build succeeded from its **output**, not its exit code. `pcf-scripts build` **exits 0 when webpack fails** (it logs `[build] Failed:` / `[pcf-1033]` and returns without rethrowing), so a bare `npm run build:prod` followed by "copy `bundle.js` and pack" can ship the PREVIOUS bundle. `scripts/Invoke-PcfBuildProd.ps1` applies the rule and exits 1 on failure (found 2026-10-04: CI reported 17/18 PCFs passing when 9 had failed)
- ✅ **MUST** copy build output files from `out/` to Solution: `bundle.js`, `ControlManifest.xml`, and `styles.css` (if produced)
- ✅ **MUST** use `pack.ps1` (not `Compress-Archive` — backslashes break import)
- ✅ **MUST** use unmanaged solution (ADR-022)
- ✅ **MUST** use publisher `Spaarke` with prefix `sprk_`
- ✅ **MUST** use `npm run build:prod` for production deploys — runs `pcf-scripts build --buildMode production` which enables tree-shaking + minification. Default `npm run build` runs **development mode** and produces a bundle 10–15× larger because tree-shaking is disabled. See [Bundle Size & Production Mode](#bundle-size--production-mode) below.
- ❌ **NEVER** use `pac pcf push`: it rebuilds in development mode, bypasses the Solution folder and leaves `PowerAppsToolsTemp` solutions behind. The command stops at a permission prompt (`.claude/settings.json`)
- ❌ **NEVER** reuse old solution ZIPs
- ❌ **NEVER** skip shared lib compilation when shared components were modified — stale `dist/` causes silent failures

### Bundle Size & Production Mode (CRITICAL — verified 2026-05-14)

`pcf-scripts build` defaults to **development mode**. Webpack `mode: 'development'` disables:
- Tree-shaking — every imported barrel pulls in everything reachable, including `@fluentui/react-icons` chunk files (~500 KB each).
- Minification — variable names, whitespace, dead code all preserved.

Result: a development build is 5 to 15 times the size of the production build of the same control.

**Always invoke `npm run build:prod`** for any build that will be packed + imported to Dataverse. The script must be:
```json
"build:prod": "pcf-scripts build --buildMode production"
```

**Common malformed variants seen in this repo (DO NOT USE)**:
- `"pcf-scripts build --production"` — silently ignored, falls through to dev mode
- `"pcf-scripts build -- --mode production"` — passes `--mode production` as a webpack arg AFTER `--`, but pcf-scripts already configures webpack's mode internally; ignored

**Expected size: the committed bundle of the same control.** Production bundles in this repo run from 13 KB (SpaarkeGridCustomizer) to about 1.2 MB (SemanticSearchControl, TrackingFieldTrio); there is no single target. Compare the fresh build with the committed `Solution/Controls/.../bundle.js` before Step 3 overwrites it:
```bash
stat -c '%s bytes' out/controls/*/bundle.js Solution/Controls/*/bundle.js
```
A fresh build more than twice the committed size means development mode or a missing platform library: fix the build before packing (guide, "Platform libraries and large bundles").

---

## Find your control's paths

`{Folder}` is the folder under `src/client/pcf/`. Build from `{Folder}` itself, never from the inner source folder. The output folder is whatever `out/controls/` contains after the build (`control`, or the control's name); the schema folder is the one already in `Solution/Controls/`. Never rename either.

| {Folder} | Manifest in | Solution unique name |
|---|---|---|
| CommunicationActions, CommunicationAttachments, CommunicationConnections, CommunicationConversationPanel, CommunicationMessageActions, CommunicationTimeline, CommunicationTimelineRegarding | `{Folder}/{Folder}/` | `{Folder}Solution` |
| DocumentRelationshipViewer | `{Folder}/{Folder}/` | `SpaarkeDocumentRelationshipViewer` |
| FormWizardHost | `control/` | `SpaarkeFormWizardHost` |
| RecordHeader, RecordSection | `control/` | `RecordHeaderPcf`, `RecordSectionPcf` |
| RegardingResolver, ScopeConfigEditor | `{Folder}/{Folder}/` | `{Folder}Solution` |
| RelatedDocumentCount | `{Folder}/{Folder}/` | `SpaarkeRelatedDocumentCount` |
| SemanticSearchControl | `{Folder}/{Folder}/` | `SpaarkeSemanticSearch` |
| SpaarkeGridCustomizer, TrackingFieldTrio | folder root | `{Folder}Solution` |
| SpeDocumentViewer (its folder is `solution/`, lowercase) | `control/` | `SpaarkeSpeDocumentViewer` |
| VisualHost | `control/` | `VisualHostSolution` |

FormWizardHost, RecordHeader and RecordSection: `pack.ps1` copies from `out/` itself, so Step 3 is done by Step 4. A control not in this table: read its `Solution/pack.ps1` and `Solution/solution.xml` first, then add its row here.

---

## Progress Checklist

Copy this into your working notes and tick each item as you go:

```
- [ ] Step 1: Version Bump (every location in the table)
- [ ] Step 1.5: Compile Shared Library (if modified)
- [ ] Step 2: Build Fresh
- [ ] Step 3: Copy Build Output to Solution
- [ ] Step 4: Pack Solution ZIP
- [ ] Step 5: Import to Dataverse
- [ ] Step 6: Verify (solution version equals the ZIP `<Version>`, importjob `progress` is 100, live bundle sha256 equals the packed one)
```

## Deployment Steps

### Step 1: Version Bump

Before building, update the version in every location of the table under "Version Bump: Every Location" (row 4 is done by Step 3). The build propagates the version from `ControlManifest.Input.xml` into the build output.

### Step 1.5: Compile Shared Library (if modified)

If ANY files in `src/client/shared/Spaarke.UI.Components/src/` were modified, compile `dist/` BEFORE the PCF build. See "Shared Library Dependency" section above for commands.

**In a FRESH worktree** (the recommended deploy source — a short-path worktree of master), the shared libraries have no `node_modules` or `dist/` yet. Build them in this order before the first PCF build, each with `npm install --legacy-peer-deps --no-audit --no-fund` then `npm run build` (found 2026-10-09, task 125):
1. `src/client/shared/Spaarke.Auth` — every PCF consumes its `dist/`.
2. `src/client/shared/Spaarke.UI.Components` — or let the PCF's `prebuild:prod` hook build it once 1 exists. (The separate `Spaarke.SdapClient` step that came before it is gone: that client is part of ui-components since 2026-11-24.)
3. `src/client/shared/Spaarke.Communication.Components` — `npm install` only, for the Communication* PCFs.
4. `src/client/shared/Spaarke.Visuals` — `npm install` only, for VisualHost, which bundles its source; without it the build fails with `Can't resolve '@fluentui/react-icons'` (found 2026-10-10, task 127).
5. `src/client/code-pages/DocumentRelationshipViewer` — `npm install` only, for the DocumentRelationshipViewer PCF, which compiles that code page's `src/`; without it the build fails with `TS2307: Cannot find module '@spaarke/auth'` / `'@xyflow/react'` (found 2026-10-10).

**Is dev behind master? Compare bundles, not versions.** `build:prod` is reproducible: a fresh build of an unchanged control is byte-for-byte the `cc_<Namespace>.<Control>/bundle.js` that dev serves (verified 2026-10-10 on SemanticSearchControl and VisualHost). So a control whose fresh master build differs from dev's published bundle carries undeployed changes, often from a shared library and not its own folder, even when the version numbers match. Such a control needs a version bump and a deploy. Ignore a difference of a few bytes that is only CRLF vs LF in the leading license comment.

**Run `pack.ps1` from inside the `Solution` folder** (`cd Solution; pwsh -File pack.ps1`): several pack scripts build the ZIP path relative to the process's working directory, not the script's, and fail when started from elsewhere.

### Step 2: Build Fresh

```bash
cd src/client/pcf/{Folder}   # stay here for Steps 2-5
rm -rf out/ bin/                  # a failed build must leave NO bundle behind to copy
pwsh -File ../../../../scripts/Invoke-PcfBuildProd.ps1 -PcfPath .
# Runs `npm run build:prod` and exits 1 if the build failed. STOP on a non-zero exit:
# do not copy, pack or import. A bare `npm run build:prod` exits 0 even when webpack fails.

# Compare with the committed bundle (see "Bundle Size & Production Mode"): more than twice its size is a failed build.
stat -c '%s bytes' out/controls/*/bundle.js Solution/Controls/*/bundle.js
```

### Step 3: Copy Build Output to Solution

```bash
OUT=$(ls -d out/controls/*/ | head -1)          # control/ or the control's name
DEST=$(ls -d Solution/Controls/*/ | head -1)    # the existing schema folder
cp "$OUT"bundle.js "$OUT"ControlManifest.xml "$DEST"
[ -f "$OUT"styles.css ] && cp "$OUT"styles.css "$DEST"   # Griffel-only controls produce none
```

Copy every file the build produced and nothing else. The Solution copy of `ControlManifest.xml` always comes from the build; never edit it by hand.

### Step 4: Pack Solution ZIP

```bash
cd Solution
powershell -ExecutionPolicy Bypass -File pack.ps1
```

**Verify ZIP contents** (optional but recommended on first deploy):
```powershell
Add-Type -AssemblyName System.IO.Compression.FileSystem
$z = [System.IO.Compression.ZipFile]::OpenRead("bin/{SolutionName}_vX.Y.Z.zip")
$z.Entries | ForEach-Object { "$($_.FullName) - $($_.Length) bytes" }
$z.Dispose()
```

**Expected ZIP structure** (no `WebResources/` folder):
```
solution.xml                                           ← lowercase
customizations.xml                                     ← lowercase
[Content_Types].xml
Controls/{schema folder}/bundle.js
Controls/{schema folder}/ControlManifest.xml
Controls/{schema folder}/styles.css
Controls/{schema folder}/css/*.css  (if applicable)
```

### Step 5: Import to Dataverse

```bash
pwsh scripts/Import-SolutionScoped.ps1 -EnvironmentUrl <url> -ZipPath bin/{SolutionName}_vX.Y.Z.zip -SolutionUniqueName {SolutionName}
```

(No "disable CPM" step any more: `Directory.Packages.props` was removed on 2026-11-10. A worktree branched before that may still have it; if `pac` reports NU1008 there, rename it aside for the command.)

### Step 6: Verify

🚨 **`pac solution import` exits 0 when the import FAILS**, so `Import-SolutionScoped.ps1` can print "Imported and scoped-published" for an import that did nothing, then publish the OLD bundle (#1591, found 2026-10-10). Until #1591 is fixed, confirm every import from Dataverse:

```powershell
# The solution version must equal the ZIP's <Version>; if not, read the newest importjob's data for the error
GET {org}/api/data/v9.2/solutions?$select=uniquename,version,modifiedon&$filter=uniquename eq '{SolutionName}'
GET {org}/api/data/v9.2/importjobs?$select=solutionname,progress,data&$filter=solutionname eq '{SolutionName}'&$orderby=createdon desc&$top=1
```

A `progress` below 100 means the import failed; the `data` XML holds the `result="failure"` text.

Then compare the live bundle with the one you packed. Run this in the `Solution` folder, where Step 4 left you. Do not judge by `customcontrols.version`: it stays at the old value after a good import.

```powershell
$org = 'https://<org>.crm.dynamics.com'; $wr = 'cc_<Namespace>.<Control>/bundle.js'   # the name in ControlManifest.xml
$h = @{ Authorization = "Bearer $(az account get-access-token --resource $org --query accessToken -o tsv)" }
$row = (Invoke-RestMethod -Headers $h -Uri "$org/api/data/v9.2/webresourceset?`$select=content&`$filter=name eq '$wr'").value
if (@($row).Count -ne 1) { throw "$wr not found" }
# CRLF is folded to LF on both sides: a Windows checkout changes the leading license comment.
function Get-BundleHash([byte[]]$Bytes) { $l = [Text.Encoding]::Latin1; [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($l.GetBytes($l.GetString($Bytes).Replace("`r`n", "`n")))) }
$live = Get-BundleHash ([Convert]::FromBase64String($row[0].content))
$local = Get-BundleHash ([IO.File]::ReadAllBytes((Resolve-Path 'Controls/*/bundle.js').Path))
"live $live"; "local $local"; "match: $($live -eq $local)"
```

A mismatch means the old bundle is still published.

```bash
pac solution list | grep -i "{SolutionName}"
```

Hard refresh browser (`Ctrl+Shift+R`) and verify version footer in the PCF control.

If verification fails: fix the cause, redeploy, and re-run verification; do not report success until it passes.

---

## When the owner imports the ZIP himself

Do Steps 1 to 4, then give him the exact ZIP path and name. The import still has to publish the bundle web resources (`cc_<Namespace>.<Control>/bundle.js`, `styles.css`), which `Import-SolutionScoped.ps1` does and a portal import does not: say so.

## After the first deploy of a new control

- **Field control:** open the form in the designer, bind the control to its field, save and publish the form.
- **Custom Page control:** create the Custom Page in the solution, add the control, bind its property, publish; add the page to the app's sitemap and publish the app.

## Custom Page controls: what differs

- The manifest is in the folder root and the build output is `out/controls/` with no subfolder.
- Three copies must agree: the Dataverse registry, `Solution/Controls/`, and the copy embedded in the canvas app. Import the solution (registry) FIRST. Opening the page in Power Apps Studio before that can downgrade the control to the registry's older version.
- No `styles.css` is usual. Bundles of 1 to 5 MB are normal for a whole workspace.

---

## Troubleshooting

| Error | Cause | Fix |
|-------|-------|-----|
| `The solution file is invalid...must contain solution.xml, customizations.xml` | ZIP entry names are wrong casing | Ensure pack.ps1 maps to **lowercase** ZIP entry names |
| `Root component missing for custom control` | Empty `<RootComponents />` in solution.xml | Add `<RootComponent type="66" schemaName="..." behavior="0" />` |
| `component sprk_xyz.js of type 61 is not declared` | Web resource in customizations.xml but not in RootComponents, or GUID mismatch | **Remove all web resources from PCF solution.** PCF = PCF only. |
| `unexpected error` (no details) | Wrong customizations.xml format OR missing [Content_Types].xml entries | Check: 1) `<Name>` child elements (not attributes), 2) `.js`/`.css` in [Content_Types].xml |
| Bundle is 8MB | Missing platform libraries | Ensure `<platform-library>` entries in manifest, verify `featureconfig.json` has `"pcfReactPlatformLibraries": "on"` |
| Version didn't update in browser | ControlManifest.Input.xml version not incremented | Update #1 location FIRST, rebuild, redeploy |
| PCF shows old behavior after import | Dataverse control cache | `pac solution delete --solution-name X` then reimport |
| Solution imports but shows 0 components | `customizations.xml` has an empty `<CustomControls />` | Add the `<CustomControl>` entry with `<Name>` and `<FileName>` (guide, "Solution File Requirements"), repack, import |
| `Component with same name already exists`, or two versions of one control | An orphaned control from an old namespace | `GET {org}/api/data/v9.2/customcontrols?$select=name,version`, delete the orphan by id, reimport. Never change a control's namespace |
| One browser shows the old control, another the new | Browser cache | Check in a private window before redeploying |
| `Cannot create property '_updatedFibers'` / `createRoot is not a function` | React 18 API on the React 16 runtime | `ReactDOM.render()` from `react-dom` (ADR-022) |
| `CustomControls Source File styles.css does not exist` | The manifest lists `styles.css` but it was not copied | Copy every build output file (Step 3) |
| Shared component changes not appearing | Stale `dist/` in shared lib — `tsc` build failed, webpack bundled old compiled JS | **Compile shared lib `dist/` first** (see Step 1.5). Verify `dist/` timestamps are newer than source edits. |
| Multiple rebuilds with no visible change | Same as above — shared lib `dist/` not recompiled | Check `stat -c '%y'` on dist vs src files. If dist is older, shared lib was never recompiled. |

---

## Relationship to Other Skills

| Skill | Relationship |
|-------|-------------|
| **dataverse-deploy** | Solution export and import, web resources, PAC auth. It holds no PCF steps. |
| **task-execute** | May invoke `pcf-deploy` when task tags include `pcf` + `deploy` |
| **adr-aware** | ADR-006 (PCF over webresources), ADR-022 (React 16), ADR-021 (Fluent v9) |
| **code-page-deploy** | For Code Page web resources (HTML). PCF solutions do NOT include code pages. |
| **bff-deploy** | For BFF API deployment to Azure App Service |

---

## Related ADRs

| ADR | Relevance |
|-----|-----------|
| [ADR-006](../../../docs/adr/ADR-006-prefer-pcf-over-webresources.md) | PCF over legacy webresources |
| [ADR-021](../../../docs/adr/ADR-021-fluent-ui-design-system.md) | Fluent UI v9 design system |
| [ADR-022](../../../docs/adr/ADR-022-pcf-platform-libraries.md) | React 16 compatibility, platform libraries |

> **Path fix 2026-05-17**: ADR-006 and ADR-021 filenames updated to actual repo filenames (`ADR-006-prefer-pcf-over-webresources.md` not `ADR-006-pcf-over-webresources.md`; `ADR-021-fluent-ui-design-system.md` not `ADR-021-fluent-design-system.md`). All 3 ADR links verified to resolve.

---

## Failure Modes & Recovery

| Failure | Cause | Prevention / Recovery |
|---|---|---|
| PCF bundle size jumps 5-10× after rebuild (e.g., 440KB → 6.7MB) | `npm run build` (dev mode, no tree-shaking) used instead of `npm run build:prod` | **This is the AP-1 origin.** See [FAILURE-MODES.md#AP-1](../../FAILURE-MODES.md#ap-1-skill-prescribes-x-but-x-is-wrong). ALWAYS use `npm run build:prod` for production deploys. Verify bundle size post-build matches expected ranges (skill's Bundle Size & Production Mode section). |
| `npm run build:prod` script silently runs dev mode | Wrong flag in `package.json` (`--production` or `-- --mode production` instead of `--buildMode production`) | Verify each PCF's `package.json` `build:prod` script invokes `pcf-scripts build --buildMode production`. Phase 0 inventory caught 3 PCFs with wrong flags; fix at the package.json level. |
| Solution import succeeds but PCF doesn't appear in form | Schema-name convention drift: `sprk_Sprk.<ControlName>` vs `sprk_Spaarke.Controls.<ControlName>` | Verify the schema name in `ControlManifest.xml` matches what's expected in the Form designer. Both conventions exist in the wild — must match exactly. |
| Bundle deployed but React not initializing | `ControlManifest.Input.xml` `<platform-library>` for React 16 not declared correctly | Per ADR-022, PCF declares React 16 via `<platform-library name="React" version="16.x.x" />`. Without this, ReactDOM doesn't bootstrap. |
| Multiple PCFs in one solution but only one deploys | Solution XML missing entries for second PCF | Each PCF needs its own `<RootComponent>` in `solution.xml` + matching directory structure. Don't try to deploy 2 controls from 1 solution unless explicitly set up. |
| `pac solution import` fails with cryptic XML errors | XML templates in this skill body need updating OR solution.xml structure drifted from PAC CLI expectations | The XML templates in this skill body are kept inline (not extracted to references/) per Phase 2b Wave 2d dereferencing-reliability concern. If templates drift from current PAC CLI behavior, update them here in-place. |
| `pac solution import` fails with `The 'description-key' attribute is invalid - The value '...' is invalid according to its datatype 'noAposStringType' - The Pattern constraint failed.` | Apostrophe (`'`) in any `description-key` attribute value in `ControlManifest.Input.xml`. Dataverse PCF XSD validation rejects literal single quotes in description-key attributes — `noAposStringType` is a regex pattern that excludes them. The XML attribute itself can be single-quoted (parses fine), but the *value content* must not contain apostrophes. | **Remove all apostrophes from description-key values** in `ControlManifest.Input.xml`. Common cases: possessives (`entity's` → `host entity`), inline examples (`'sprk_todo'` → `sprk_todo`). Apostrophes in XML *comments* are fine (XSD skips comments). Discovered 2026-06-25 during RegardingResolver v1.2.0 deploy; recurred 2026-10-10 (task 127, SemanticSearchControl 1.1.85 + VisualHost 1.4.40), where pac still exited 0 (#1591). **Enforced by** `tests/Spaarke.ArchTests/PcfManifestKeyAttributeGuardTests.cs` (Tier 1, blocking). |

---

*For Claude Code: This skill handles PCF control deployment ONLY. For web resources and other Dataverse components, use `dataverse-deploy` or deploy via Dataverse UI.*
