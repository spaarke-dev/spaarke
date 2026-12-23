# PCF Deployment Guide (reference)

> **This guide is reference material, not a procedure.** The one procedure for building, packing and deploying a PCF control is the `pcf-deploy` skill (`.claude/skills/pcf-deploy/SKILL.md`). This guide explains the files that procedure touches.

> **Last Updated**: 2026-12-23
>
> **Related Skill**: `.claude/skills/pcf-deploy/SKILL.md`

---

## Two Control Types

There are two PCF control types:

| Aspect | Field-Based PCF | Custom Page PCF |
|--------|----------------|-----------------|
| **Attached to** | Entity field on a form | Standalone page in model-driven app |
| **Source structure** | `control/` subfolder for source files | Source files in control root directory |
| **Build output path** | `out/controls/control/` | `out/controls/` (no `control/` subfolder) |
| **ControlManifest.Input.xml location** | `control/ControlManifest.Input.xml` | `ControlManifest.Input.xml` (root) |
| **React version in manifest** | `16.14.0` | `16.14.0` (even if code uses React 18 createRoot) |
| **Required `<property>` node** | Yes (bound to field) | Yes (can be dummy `SingleLine.Text` with `required="false"`) |
| **`styles.css` produced** | Usually yes | Often no (Griffel CSS-in-JS compiles into bundle) |
| **Bundle size** | 13 KB to about 1.2 MB in this repo; compare with the control's committed bundle | 1-5 MB typical (full app with many components) |
| **Post-import** | Bind to field on form | Create Custom Page, add to app sitemap |
| **Example** | EventFormController | LegalWorkspace |

---

## Schema Name Convention (CRITICAL)

The control schema name used throughout the solution MUST match the ControlManifest.Input.xml exactly:

```
Schema name = {publisherPrefix}_{namespace}.{constructor}
```

**Read from ControlManifest.Input.xml**:
```xml
<control namespace="Spaarke" constructor="LegalWorkspace" ...>
```
**Publisher prefix**: `sprk`

**Correct schema name**: `sprk_Spaarke.LegalWorkspace`

This name MUST appear identically in ALL of:
- `solution.xml` RootComponent `schemaName` attribute
- `customizations.xml` CustomControl `<Name>` element
- `customizations.xml` CustomControl `<FileName>` path
- Solution `Controls/` folder name
- `pack.ps1` `$ControlFolderName` variable

**The name comes from the manifest, never from a pattern.** Controls in this repo use several namespaces (`Spaarke.Controls`, `Spaarke.Records`, `Spaarke.Visuals`, `Sprk`, ...). A schema name that does not equal `sprk_{namespace}.{constructor}` causes `"Root component missing for custom control"`. Never rename an existing control's namespace: it orphans the deployed control.

**To derive the correct name**:
1. Open `ControlManifest.Input.xml`
2. Read `namespace` and `constructor` attributes from `<control>`
3. Combine: `sprk_{namespace}.{constructor}`

| Manifest | namespace | constructor | Correct Schema Name |
|----------|-----------|-------------|-------------------|
| EventFormController | Spaarke | EventFormController | `sprk_Spaarke.EventFormController` |
| LegalWorkspace | Spaarke | LegalWorkspace | `sprk_Spaarke.LegalWorkspace` |
| AiToolAgent | Spaarke | AiToolAgent | `sprk_Spaarke.AiToolAgent` |

---

## URL Construction Convention (cross-env consistency)

When PCF controls call the BFF API, they MUST use the URL construction pattern from `runtimeConfig.ts`:

```typescript
import { getBffBaseUrl } from './config/runtimeConfig';
// getBffBaseUrl() returns HOST ONLY (no /api suffix) — normalizeBffBaseUrl() in @spaarke/auth strips /api if present
// Callers MUST include /api in path:
const url = `${getBffBaseUrl()}/api/documents/${documentId}/content`;  // ✅ CORRECT
const wrong = `${getBffBaseUrl()}/communications/send`;                 // ❌ MISSING /api → 404 from BFF
```

**Discovery context (2026-05-25)**: Phase 5 demo cutover surfaced 3 LegalWorkspace code sites that violated this convention (commit `2561ce37`). The bug was latent in BOTH dev and demo deployed bundles — only manifested when the Email Document feature was exercised. Prevention: code review must verify every `${getBffBaseUrl()}/{path}` includes `/api`; typed wrappers (e.g., `communicationApi.ts`) prevent the bug by design.

**Dataverse env var format**: `sprk_BffApiBaseUrl` can be host-only or include `/api`; both work because `normalizeBffBaseUrl()` strips the suffix. Maintain consistent format across envs for operator clarity.

---

## 🚨 PCF Solution = PCF Control ONLY

**A PCF deployment solution MUST contain only the PCF control.** Do NOT add:
- ❌ Web resources (`sprk_*.js`, `sprk_*.html`)
- ❌ Entity definitions
- ❌ Ribbon customizations
- ❌ Any other component types

**Why**: Web resources require real Dataverse GUIDs in `<WebResourceId>`. Using placeholder GUIDs causes import failures: `"component sprk_xyz.js of type 61 is not declared in the solution file as a root component"`. Web resources should be managed separately via the Dataverse UI or a dedicated web resource solution.

**The solution.xml `<RootComponents>` section MUST only contain:**
```xml
<RootComponents>
  <RootComponent type="66" schemaName="sprk_Spaarke.Controls.{ControlName}" behavior="0" />
</RootComponents>
```
- Type `66` = Custom Control (PCF). This is the ONLY type that belongs in a PCF solution.
- Do NOT add type `61` (WebResource) entries.

**The customizations.xml MUST only contain `<CustomControls>` — no `<WebResources>` section.**

---

## 🚨 File Name Casing in ZIP

**Dataverse requires specific lowercase file names inside the solution ZIP.** The XML files on disk can use any casing (e.g., `Solution.xml`, `Customizations.xml`), but the **ZIP entry names MUST be lowercase**:

| ZIP Entry Name (MUST be exact) | Disk File Name (any casing) |
|--------------------------------|---------------------------|
| `solution.xml` | `Solution.xml`, `solution.xml` |
| `customizations.xml` | `Customizations.xml`, `customizations.xml` |
| `[Content_Types].xml` | `[Content_Types].xml` |

**The `pack.ps1` script handles this mapping.** When creating ZIP entries, the entry name (second parameter) controls what appears in the ZIP — the disk file name is irrelevant.

**If you get:** `"The solution file is invalid. The compressed file must contain solution.xml, customizations.xml, and [Content_Types].xml"`
→ Check that the ZIP entry names are lowercase (not the disk file names).

---

## Deployment procedure

Use the `pcf-deploy` skill. It covers the version bump, the shared-library build order, `build:prod`, copying the output, `pack.ps1`, the scoped import, verification and the Custom Page differences.

---

## ControlManifest.Input.xml Requirements

### Field-Based PCF

```xml
<manifest>
  <control namespace="Spaarke" constructor="{ControlName}" version="X.Y.Z"
           display-name-key="{Display Name}" description-key="{Description}"
           control-type="standard">
    <external-service-usage enabled="false" />
    <property name="{fieldName}" display-name-key="{Label}"
              description-key="{Desc}" of-type="SingleLine.Text"
              usage="bound" required="true" />
    <resources>
      <code path="index.ts" order="1" />
      <css path="styles.css" order="2" />
      <platform-library name="React" version="16.14.0" />
      <platform-library name="Fluent" version="9.46.2" />
    </resources>
  </control>
</manifest>
```

### Custom Page PCF

```xml
<manifest>
  <control namespace="Spaarke" constructor="{ControlName}" version="X.Y.Z"
           display-name-key="{Display Name}" description-key="{Description}"
           control-type="standard">
    <external-service-usage enabled="false" />
    <!-- Custom Pages still require at least one property node -->
    <property name="boundField" display-name-key="Bound Field"
              description-key="Text field to attach this control to"
              of-type="SingleLine.Text" usage="bound" required="false" />
    <resources>
      <code path="index.ts" order="1" />
      <!-- NO css path if using Griffel (makeStyles) exclusively -->
      <platform-library name="React" version="16.14.0" />
      <platform-library name="Fluent" version="9.46.2" />
    </resources>
    <feature-usage>
      <uses-feature name="WebAPI" required="true" />
      <uses-feature name="Utility" required="true" />
    </feature-usage>
  </control>
</manifest>
```

**Key differences for Custom Page manifest**:
- `<property>` node is required by pcf-scripts validation (pcf-1042 error if missing), even though Custom Pages don't bind to entity fields. Use `required="false"`.
- `<feature-usage>` section needed if the control uses WebAPI or Utility features.
- No `<css path="styles.css">` if all styles are Griffel/makeStyles (CSS-in-JS compiles into bundle.js).
- React version MUST be `16.14.0` in the manifest (pcf-scripts requirement), even if code uses React 18 `createRoot` API. The Dataverse runtime provides the actual React version.
- Fluent version MUST be a specific release like `9.46.2` (not just `"9"` -- causes pcf-1063 error).

---

## Solution File Requirements

### [Content_Types].xml

**MUST include `.js` and `.css` entries.** Missing entries cause "unexpected error" with no useful message.

```xml
<?xml version="1.0" encoding="utf-8"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension="xml" ContentType="application/octet-stream" />
  <Default Extension="js" ContentType="application/octet-stream" />
  <Default Extension="css" ContentType="application/octet-stream" />
</Types>
```

**Note**: Keep the `.css` entry even if no styles.css is produced. It does no harm and prevents errors if styles.css is added later.

### solution.xml

**CRITICAL: `<RootComponents>` MUST list the PCF control (type 66) ONLY. Do NOT add web resources (type 61).**

```xml
<ImportExportXml version="9.2.25124.178" SolutionPackageVersion="9.2" languagecode="1033"
    generatedBy="CrmLive" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
    OrganizationVersion="9.2.25124.178" OrganizationSchemaType="Standard"
    CRMServerServiceabilityVersion="9.2.25124.00180">
  <SolutionManifest>
    <UniqueName>Spaarke{ControlName}</UniqueName>
    <Version>X.Y.Z</Version>
    <Managed>0</Managed>
    <Publisher>
      <UniqueName>Spaarke</UniqueName>
      <CustomizationPrefix>sprk</CustomizationPrefix>
      <CustomizationOptionValuePrefix>65949</CustomizationOptionValuePrefix>
      <!-- Full publisher block required - copy from working solution -->
    </Publisher>
    <RootComponents>
      <RootComponent type="66" schemaName="sprk_{Namespace}.{Constructor}" behavior="0" />
    </RootComponents>
    <MissingDependencies />
  </SolutionManifest>
</ImportExportXml>
```

### customizations.xml

**CRITICAL FORMAT RULES:**
- ❌ **WRONG:** `<CustomControl Name="...">` (attribute format)
- ✅ **CORRECT:** `<CustomControl><Name>...</Name>` (child element format)
- ✅ **MUST include:** `<EntityDataProviders />` element
- ❌ **MUST NOT include:** `<WebResources>` section (PCF solutions are PCF-only)

**Wrong format causes "unexpected error" with no useful message.**

```xml
<ImportExportXml xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
    OrganizationVersion="9.2.25124.178" OrganizationSchemaType="Standard"
    CRMServerServiceabilityVersion="9.2.25124.00180">
  <Entities />
  <Roles />
  <Workflows />
  <FieldSecurityProfiles />
  <Templates />
  <EntityMaps />
  <EntityRelationships />
  <OrganizationSettings />
  <optionsets />
  <CustomControls>
    <CustomControl>
      <Name>sprk_{Namespace}.{Constructor}</Name>
      <FileName>/Controls/sprk_{Namespace}.{Constructor}/ControlManifest.xml</FileName>
    </CustomControl>
  </CustomControls>
  <EntityDataProviders />
  <Languages>
    <Language>1033</Language>
  </Languages>
</ImportExportXml>
```

### pack.ps1

**MUST use `System.IO.Compression` for forward slashes.** `Compress-Archive` breaks import.

**MUST use only ASCII characters.** Em dashes, smart quotes, and other non-ASCII characters cause PowerShell parsing errors.

**CRITICAL: ZIP entry names MUST be lowercase** for `solution.xml` and `customizations.xml` — even if the disk files use different casing. The entry name (string parameter in `CreateEntryFromFile`) controls what appears in the ZIP.

The pack.ps1 should:
1. Auto-detect version from solution.xml (not hardcoded)
2. Validate required files exist (bundle.js, ControlManifest.xml)
3. Treat styles.css as optional (may not exist for Griffel-based controls)
4. Exclude non-deployment files (README, .txt files) from the ZIP
5. Verify bundle size against NFR limits
6. Use `System.IO.Compression.ZipFile` with forward-slash entry names

```powershell
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

if (-not (Test-Path "bin")) { New-Item -ItemType Directory -Path "bin" | Out-Null }
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }

$zip = [System.IO.Compression.ZipFile]::Open($zipPath, 'Create')
try {
    # Root XML files - ZIP entry names MUST be lowercase
    # Disk files may use any casing (e.g., Solution.xml, Customizations.xml)
    # but the ZIP entry name parameter controls what Dataverse sees
    @(
        @{ Disk = 'Solution.xml';       Entry = 'solution.xml' },
        @{ Disk = 'Customizations.xml'; Entry = 'customizations.xml' }
    ) | ForEach-Object {
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $zip, (Join-Path $PSScriptRoot $_.Disk), $_.Entry,
            [System.IO.Compression.CompressionLevel]::Optimal
        ) | Out-Null
    }

    # [Content_Types].xml - create in-memory (exact casing required)
    $contentTypes = @'
<?xml version="1.0" encoding="utf-8"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension="xml" ContentType="application/octet-stream" />
  <Default Extension="js" ContentType="application/octet-stream" />
  <Default Extension="css" ContentType="application/octet-stream" />
</Types>
'@
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($contentTypes)
    $entry = $zip.CreateEntry("[Content_Types].xml", [System.IO.Compression.CompressionLevel]::Optimal)
    $stream = $entry.Open()
    $stream.Write($bytes, 0, $bytes.Length)
    $stream.Close()

    # PCF Control files ONLY (no web resources)
    $controlsDir = Join-Path $PSScriptRoot 'Controls\sprk_Spaarke.Controls.{ControlName}'
    Get-ChildItem -Path $controlsDir -File | ForEach-Object {
        $entryName = 'Controls/sprk_Spaarke.Controls.{ControlName}/' + $_.Name
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $zip, $_.FullName, $entryName, [System.IO.Compression.CompressionLevel]::Optimal
        ) | Out-Null
    }
    # Include CSS subfolder if it exists
    $cssDir = Join-Path $controlsDir 'css'
    if (Test-Path $cssDir) {
        Get-ChildItem -Path $cssDir -File | ForEach-Object {
            $entryName = 'Controls/sprk_Spaarke.Controls.{ControlName}/css/' + $_.Name
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, $_.FullName, $entryName, [System.IO.Compression.CompressionLevel]::Optimal
            ) | Out-Null
        }
    }
} finally { $zip.Dispose() }
Write-Host "Created: $zipPath"
```

See the [RecordHeader pack.ps1](../../src/client/pcf/RecordHeader/Solution/pack.ps1) for a working reference implementation.

---

## Project Structure

### Field-Based PCF

```
src/client/pcf/{ControlName}/
+-- control/                              # Source code
|   +-- ControlManifest.Input.xml
|   +-- index.ts
|   +-- {Component}.tsx
|   +-- styles.css                        # Source CSS (if any)
+-- Solution/                             # Solution package
|   +-- Controls/sprk_{Namespace}.{Constructor}/
|   |   +-- bundle.js                     # <- Copy from out/controls/control/
|   |   +-- ControlManifest.xml           # <- Copy from out/controls/control/
|   |   +-- styles.css                    # <- Copy from out/controls/control/
|   +-- solution.xml
|   +-- customizations.xml
|   +-- [Content_Types].xml
|   +-- pack.ps1
|   +-- bin/                              # Output ZIPs
+-- out/controls/control/                 # Build output (note: control/ subfolder)
+-- featureconfig.json
+-- webpack.config.js                     # Optional (for icon tree-shaking)
```

### Custom Page PCF

```
src/client/pcf/{ControlName}/
+-- ControlManifest.Input.xml             # Source manifest (in root, NOT control/)
+-- index.ts                              # PCF entry point
+-- LegalWorkspaceApp.tsx                  # Root React component
+-- components/                           # React components
+-- hooks/                                # React hooks
+-- services/                             # API service layer
+-- types/                                # TypeScript types
+-- utils/                                # Utility functions
+-- Solution/                             # Solution package
|   +-- Controls/sprk_{Namespace}.{Constructor}/
|   |   +-- bundle.js                     # <- Copy from out/controls/ (no control/ subfolder!)
|   |   +-- ControlManifest.xml           # <- Copy from out/controls/
|   |   +-- styles.css                    # <- Copy if produced (may not exist with Griffel)
|   +-- solution.xml
|   +-- customizations.xml
|   +-- [Content_Types].xml
|   +-- pack.ps1
|   +-- bin/                              # Output ZIPs
+-- out/controls/                         # Build output (note: NO control/ subfolder)
+-- package.json
+-- tsconfig.json
+-- featureconfig.json
+-- webpack.config.js                     # Optional
```

**Key structural difference**: Custom Page controls have source files in the root directory (not in a `control/` subfolder), and the build output goes to `out/controls/` (not `out/controls/control/`).

---

## Bundle Size

### Field-Based PCF
- Target: the size of the control's committed `Solution/Controls/.../bundle.js` (13 KB to about 1.2 MB across this repo)
- If 8MB: Missing platform libraries, building in dev mode

### Custom Page PCF
- Target: 1-5 MB (full application with many components)
- Large bundles are expected for complex workspaces
- React, ReactDOM, and FluentUI are externalized via platform libraries
- Compressed ZIP is typically 5-10x smaller than raw bundle
- If over 5MB: Consider icon tree-shaking (Fluent icon chunks are very large)

### Icon Tree-Shaking

Fluent UI icons are the largest contributor to bundle size. Add a webpack.config.js:

```javascript
module.exports = {
  optimization: { usedExports: true, sideEffects: true },
  module: {
    rules: [{
      test: /[\\/]node_modules[\\/]@fluentui[\\/]react-icons[\\/]/,
      sideEffects: false
    }]
  }
};
```

And enable in featureconfig.json:
```json
{
  "pcfReactPlatformLibraries": "on",
  "pcfAllowCustomWebpack": "on"
}
```

---

## Platform libraries and large bundles

**Use when**: PCF bundle exceeds 5MB due to bundled React/Fluent UI.

If your bundle is > 1MB, you're likely bundling React and Fluent UI. Use **platform libraries** so Dataverse provides these at runtime.

### Check Bundle Size

```bash
ls -la out/controls/*/bundle.js
# Should be 300-500KB with platform libraries, 5MB+ without
```

### Fix ControlManifest.Input.xml

Add `<platform-library>` elements:

```xml
<resources>
  <code path="index.ts" order="1" />
  <!-- Host-provided: DO NOT bundle React/Fluent -->
  <platform-library name="React" version="16.14.0" />
  <platform-library name="Fluent" version="9.46.2" />
</resources>
```

### Create featureconfig.json (CRITICAL)

pcf-scripts requires a feature flag to externalize ReactDOM:

```json
{
  "pcfReactPlatformLibraries": "on"
}
```

Without this file, React is externalized but ReactDOM is still bundled, causing React version mismatch errors at runtime.

### Enable Custom Webpack for Icon Tree-Shaking (CRITICAL for large bundles)

If your bundle is still large (>500KB) after adding platform libraries, `@fluentui/react-icons` is likely not tree-shaking. The full icon library is ~6.8MB.

**Solution**: Enable custom webpack with `sideEffects: false` for icons:

1. **Update featureconfig.json** (add `pcfAllowCustomWebpack`):
```json
{
  "pcfReactPlatformLibraries": "on",
  "pcfAllowCustomWebpack": "on"
}
```

2. **Create webpack.config.js** in control root:
```javascript
// Custom webpack configuration for PCF
// Enables tree-shaking for @fluentui/react-icons
module.exports = {
  optimization: {
    usedExports: true,
    sideEffects: true,
    innerGraph: true,
    providedExports: true
  },
  module: {
    rules: [
      {
        // Mark @fluentui/react-icons as side-effect-free
        test: /[\\/]node_modules[\\/]@fluentui[\\/]react-icons[\\/]/,
        sideEffects: false
      }
    ]
  }
};
```

**Result**: Bundle size typically drops from 5-9MB to 200-400KB.

> **⚠️ NOTE**: These settings only take effect in a production build (`npm run build:prod`, as the `pcf-deploy` skill runs it).

### Fix package.json

Move React/Fluent to `devDependencies` (type-checking only):

```json
{
  "devDependencies": {
    "@types/react": "^16.14.0",
    "@types/react-dom": "^16.9.0",
    "react": "^16.14.0",
    "react-dom": "^16.14.0",
    "@fluentui/react-components": "^9.46.0"
  }
}
```

> **Note**: Use React 16 types to match the platform runtime. See [ADR-022](../../adr/ADR-022-pcf-platform-libraries.md).

**Remove** from `dependencies`: any `react`, `react-dom`, or `@fluentui/react-*` packages (keep in devDependencies only).

> **Full details**: See [`docs/guides/PCF-DEPLOYMENT-GUIDE.md`](../../../docs/guides/PCF-DEPLOYMENT-GUIDE.md)


---

## Common Build Errors

| Error | Cause | Fix |
|-------|-------|-----|
| `The solution file is invalid. The compressed file must contain solution.xml, customizations.xml, and [Content_Types].xml` | ZIP entry names are wrong casing (e.g., `Solution.xml` instead of `solution.xml`) | Ensure pack.ps1 uses **lowercase ZIP entry names**: `solution.xml`, `customizations.xml`. The disk file casing does not matter — only the ZIP entry name string matters. |
| `pcf-1042` "At least one data-set or property should be present" | Missing `<property>` node in manifest | Add a `<property>` node (Custom Pages: use `required="false"`) |
| `pcf-1063` "Unsupported Fluent version" | Version is `"9"` instead of specific release | Change to `version="9.46.2"` (or latest installed version) |
| `TS2322` makeStyles token type mismatches | Griffel types expect narrower types than `string` | Cast token values with `as string` |
| `TS2322` invalid SkeletonItem size | Size value not in allowed set | Use only: 8, 12, 16, 20, 24, 28, 32, 36, 40, 48, 56, 64, 72, 96, 120, 128 |
| `TS2724` wrong icon names | Icon does not exist in @fluentui/react-icons | Verify exact name: use `AlertRegular` not `BellRegular`, `TaskListSquareAddRegular` not `TaskListSquareRegular` |
| Jest/test type errors | Test files included in build | Add `"exclude": ["__tests__/**", "*.test.ts", "*.test.tsx"]` to tsconfig.json |

---

## Troubleshooting (Import/Runtime)

| Error | Cause | Fix |
|-------|-------|-----|
| `Root component missing for custom control {Name}` | Schema name in solution.xml does not match `{namespace}.{constructor}` from ControlManifest | Derive correct name: `sprk_{namespace}.{constructor}` from manifest. Fix in solution.xml, customizations.xml, Controls folder name, and pack.ps1 |
| `unexpected error` | 1) Missing `.js`/`.css` in `[Content_Types].xml`, 2) Wrong `customizations.xml` format, 3) Backslashes in ZIP | Check `[Content_Types].xml` has `.js`/`.css`, verify `customizations.xml` uses `<Name>` child element (not attribute), use `pack.ps1` |
| `Root component missing for custom control` | `solution.xml` has empty `<RootComponents />` | Add `<RootComponent type="66" schemaName="sprk_Spaarke.Controls.{ControlName}" behavior="0" />` |
| `component sprk_xyz.js of type 61 is not declared as root component` | Web resource added to `customizations.xml` but not in `<RootComponents>`, or GUID doesn't match Dataverse | **Remove web resources from PCF solution entirely.** PCF solutions should contain ONLY the PCF control (type 66). Deploy web resources separately via Dataverse UI. |
| `NU1008` CPM error | A worktree branched before 2026-11-10 still has `Directory.Packages.props` | Rename it aside for the PAC command, or merge master |
| Bundle is 8MB (field-based) | Dev build (`npm run build`) or missing platform libraries | Ensure platform libraries declared; build with `npm run build:prod` via `scripts/Invoke-PcfBuildProd.ps1` |
| Build "succeeded" but the deployed control is unchanged or old | `pcf-scripts` exited 0 on a FAILED webpack build, and the stale `out/` bundle was packed | Build via `scripts/Invoke-PcfBuildProd.ps1`, which exits 1 on `[build] Failed` / `[pcf-1033]`; delete `out/` before building |
| `Source File does not exist` | Missing file in Controls folder | Copy ALL files from build output |
| Version didn't update | Stale bundle copied | Rebuild fresh, copy fresh files |
| Old features still showing | Browser cache | Hard refresh `Ctrl+Shift+R` |
| Shared component changes not appearing | Stale `dist/` in shared lib — `tsc` build failed, webpack bundled old compiled JS | **Compile shared lib `dist/` first** (see Step 1.5). Verify `dist/` timestamps are newer than source edits with `stat -c '%y'`. |
| Multiple rebuilds with no visible change | Same as above — shared lib `dist/` never recompiled | The PCF webpack resolves `@spaarke/ui-components/dist/...` to pre-compiled JS. If `dist/` is stale, ALL rebuilds bundle old code. |
| pack.ps1 parsing error | Non-ASCII characters in script | Remove em dashes, smart quotes; use only ASCII |

### Orphaned Controls

If import fails with "component already exists":

```bash
# Query for orphaned controls
GET https://{org}.crm.dynamics.com/api/data/v9.2/customcontrols?$filter=contains(name,'{ControlName}')

# Delete orphaned control
DELETE https://{org}.crm.dynamics.com/api/data/v9.2/customcontrols({guid})
```

---

## Publisher Configuration

| Setting | Value |
|---------|-------|
| Unique Name | `Spaarke` |
| Prefix | `sprk` |
| Option Value Prefix | `65949` |

---

## Checklist: Solution Package Completeness

```
src/client/pcf/{ControlName}/
├── control/                          # Source code
│   ├── ControlManifest.Input.xml
│   └── {Component}.tsx
├── Solution/                         # Solution package
│   ├── Controls/sprk_Spaarke.Controls.{ControlName}/
│   │   ├── bundle.js                 # <- Copy from out/
│   │   ├── ControlManifest.xml       # <- Copy from out/
│   │   └── styles.css                # <- Copy from out/
│   ├── solution.xml                  # Or Solution.xml (casing on disk doesn't matter)
│   ├── customizations.xml            # Or Customizations.xml (pack.ps1 handles casing)
│   ├── [Content_Types].xml
│   ├── pack.ps1
│   └── bin/                          # Output ZIPs
├── out/controls/control/             # Build output
├── featureconfig.json
└── webpack.config.js
```

Before running pack.ps1, verify ALL required files exist:

### Solution Root (3 files - always required)
- [ ] `solution.xml` - Correct version, unmanaged, Spaarke publisher
- [ ] `customizations.xml` - Uses `<Name>` child element format, has `<EntityDataProviders />`
- [ ] `[Content_Types].xml` - Has `.xml`, `.js`, `.css` extensions

### Controls Folder (2-3 files)
- [ ] `Controls/sprk_Spaarke.Controls.{Name}/bundle.js` - Fresh from build output
- [ ] `Controls/sprk_Spaarke.Controls.{Name}/ControlManifest.xml` - Fresh from build output (never hand-edited)
- [ ] `Controls/sprk_Spaarke.Controls.{Name}/styles.css` - From build output (optional for Griffel-based controls)

### Verification
- [ ] No `.txt` or `README` files in the Controls folder (excluded from ZIP)
- [ ] Bundle size under NFR limit (typically 5MB)
- [ ] Version matches across solution.xml and ControlManifest.xml
- [ ] pack.ps1 uses `System.IO.Compression` (not `Compress-Archive`)

---

## Related ADRs

- [ADR-006](../../.claude/adr/ADR-006-pcf-over-webresources.md) - PCF over legacy webresources
- [ADR-021](../../.claude/adr/ADR-021-fluent-design-system.md) - Fluent UI v9
- [ADR-022](../../.claude/adr/ADR-022-pcf-platform-libraries.md) - React 16 compatibility
