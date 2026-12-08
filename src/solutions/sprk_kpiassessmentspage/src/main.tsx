/**
 * sprk_kpiassessmentspage — KPI Assessments Matter Health drill-through Custom Page.
 *
 * **Task 035 hardening (2026-06-04)**: migrated to `<DataGridPageShell>` from
 * `@spaarke/ui-components`. The shell handles FluentProvider + theme listener
 * + box-sizing reset + `XrmDataverseClient` instantiation.
 *
 * **#3052**: the page body (parse the Matter id from the URL or the host form,
 * pass it as `parentContext`, close on back) is `<MatterDrillThroughPage>` in
 * `@spaarke/ui-components`, shared with `sprk_invoicespage`. This file is
 * the grid config id and the mount. See `docs/guides/DATAGRID-CODE-PAGE-HOST-CONTRACT.md`.
 *
 * The configjson's `behavior.parentContextFilter` (attribute=sprk_matter,
 * parentContextKey=matterId, operator=eq) overlays the FetchXML at runtime
 * (task 020 D-020-02). No business logic lives here.
 */
import * as React from "react";
import { createRoot } from "react-dom/client";
import { MatterDrillThroughPage } from "@spaarke/ui-components";

const CONFIG_ID = "3019a06e-9b5e-f111-ab0c-7c1e521545d7";
const LOG_LABEL = "sprk_kpiassessmentspage";

const root = document.getElementById("root");
if (root) {
  createRoot(root).render(
    <React.StrictMode>
      <MatterDrillThroughPage configId={CONFIG_ID} logLabel={LOG_LABEL} />
    </React.StrictMode>
  );
} else {
  // eslint-disable-next-line no-console
  console.error(`[${LOG_LABEL}] Root element not found`);
}
