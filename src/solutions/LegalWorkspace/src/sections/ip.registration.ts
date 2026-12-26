/**
 * ip.registration.ts — SectionRegistration for the IP workspace section.
 *
 * spaarke-ip-module-r1 task 041 (FR-25): ONE IP section in the Console showing `sprk_ipright`
 * across every IP type (patent, utility model, design, trademark, SPC) in the shared Dataverse
 * entity-view widget, with a type filter chip. Copies `matters.registration.ts` one-for-one: same
 * widget (`DataverseEntityViewWidget`), a new `sprk_gridconfiguration` row, Pattern D shim (the
 * widget is self-contained; no host props are forwarded except the per-instance overrides).
 *
 * Read-only grid (ADR-002 / FR-07): rows are read through the caller's own `Xrm.WebApi` session
 * (the widget's `XrmDataverseClient`), so Dataverse record access decides which rights a reader
 * sees and the grid counts only the rows it received (uac-r2 section 3c: nothing counts a record
 * the reader cannot access). Nothing here writes an IP table: "New" opens the IP create wizard
 * (`sprk_createiprightwizard`, task 042) and the BFF does the write. When the wizard closes the
 * grid is refreshed (`refreshSignal`), so a right it created shows without a manual refresh.
 *
 * DEPLOYMENT REQUIREMENT: the `sprk_gridconfiguration` row `IP_CONFIG_ID` must exist in the
 * target environment. It ships in `scripts/seed-data/reference/sprk_gridconfiguration.json`
 * (seeded to customer stamps by H12b); in dev it is created in task 048 with the owner's OK.
 *
 * Standards: ADR-002, ADR-012, ADR-021, ADR-028.
 */

import * as React from "react";
import { MessageBar, MessageBarBody } from "@fluentui/react-components";
import { CertificateRegular } from "@fluentui/react-icons";
import type {
  SectionRegistration,
  SectionFactoryContext,
  ContentSectionConfig,
} from "@spaarke/ui-components";
import { navigateToWebResourceSurfaceAsync } from "@spaarke/ui-components";
import { DataverseEntityViewWidget } from "@spaarke/ai-widgets/widgets/workspace/DataverseEntityViewWidget";
import { getBffBaseUrl } from "../config/runtimeConfig";

/**
 * sprk_gridconfiguration: 'IP Rights (Workspace)'. A fixed id (not a dev-generated one) so the
 * row can be created in any environment with this id; it is also the seed-file primary key
 * (`scripts/seed-data/reference/sprk_gridconfiguration.json`, listed in `Export-ReferenceData.ps1`).
 */
export const IP_CONFIG_ID = "00000000-0000-4000-8000-000000005020";

/** The IP create wizard code page (task 042). */
export const IP_CREATE_WIZARD_NAME = "sprk_createiprightwizard";

/**
 * "New": open the IP create wizard the way `WorkspaceGrid.openCreateWizard` opens the matter
 * wizard. `navigateToWebResourceSurfaceAsync` opens in-app when the Console's host supports the
 * wizard and falls back to a `navigateTo(webresource)` dialog otherwise.
 *
 * Never rejects. Resolves `false` when the wizard could not be opened (runtime config not initialised, no host to open
 * it in, or a dialog failure) so the section can say so. A cancelled wizard, or one already open, is not a failure.
 */
export async function openIpCreateWizard(): Promise<boolean> {
  try {
    const outcome = await navigateToWebResourceSurfaceAsync({
      webresourceName: IP_CREATE_WIZARD_NAME,
      data: `bffBaseUrl=${encodeURIComponent(getBffBaseUrl())}`,
      title: "Create New IP Right",
    });
    return outcome.failed !== true && (outcome.launched || outcome.busy === true);
  } catch (err) {
    console.error("[ip.registration] the IP create wizard could not be opened", err);
    return false;
  }
}

/**
 * The widget with the "New" handler that refreshes the grid once the wizard closes (task 042; the task 041 hand-over). The
 * handler's identity is stable (the grid rebuilds its command list when it changes); the counter is the only thing that moves.
 * A cancelled wizard refreshes too: one extra read, no state to reason about.
 */
const IpSectionContent: React.FC<{
  configId: string;
  pageSize?: number;
  availableViews?: string[];
}> = ({ configId, pageSize, availableViews }) => {
  const [refreshSignal, setRefreshSignal] = React.useState(0);
  const [openFailed, setOpenFailed] = React.useState(false);
  const onCreateNew = React.useCallback((): void => {
    setOpenFailed(false);
    void openIpCreateWizard().then(opened => {
      setOpenFailed(!opened);
      setRefreshSignal(n => n + 1);
    });
  }, []);
  return React.createElement(
    React.Fragment,
    null,
    openFailed
      ? React.createElement(
          MessageBar,
          { intent: "error", layout: "multiline" },
          React.createElement(
            MessageBarBody,
            null,
            "The New IP Right form could not be opened. Reload the page and try again."
          )
        )
      : null,
    React.createElement(DataverseEntityViewWidget, {
      data: { configId, pageSize, availableViews, onCreateNew, refreshSignal },
      widgetType: "ip-list",
    })
  );
};

export const ipRegistration: SectionRegistration = {
  id: "ip",
  label: "IP",
  description: "Your patents, trademarks, designs and other IP rights",
  icon: CertificateRegular,
  category: "data",
  defaultHeight: "480px",
  contentSizing: "clamped",

  factory(context: SectionFactoryContext): ContentSectionConfig {
    // Per-instance overrides from the LayoutJsonRow SectionInstance, as the matters section.
    const effectiveConfigId = context.sectionInstance?.configIdOverride ?? IP_CONFIG_ID;
    const instanceOverrides = context.sectionInstance?.overrides;
    return {
      id: "ip",
      type: "content",
      title: "IP",
      // Grid-backed section: DataGrid renders its own elevated header.
      hideTitle: true,
      style: { overflow: "hidden" },
      renderContent: () =>
        React.createElement(IpSectionContent, {
          configId: effectiveConfigId,
          pageSize: instanceOverrides?.pageSize,
          availableViews: instanceOverrides?.availableViews,
        }),
    };
  },
};

export default ipRegistration;
