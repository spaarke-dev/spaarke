/**
 * MatterDrillThroughPage -- the whole body of a matter-scoped DataGrid drill-through Custom Page (#3052).
 *
 * `sprk_invoicespage` and `sprk_kpiassessmentspage` each carried the same ~80-line `main.tsx`: resolve the Matter id the page was
 * opened for, hand it to {@link DataGridPageShell} as `parentContext`, and close the window on "back". They differed only by the
 * `sprk_gridconfiguration` id and their log label, which are now the two props. A page's `main.tsx` is `createRoot(...).render(<MatterDrillThroughPage
 * configId="..." logLabel="sprk_..." />)`; the mount stays in the page because `react-dom/client` is not a dependency the barrel may carry
 * (a PCF consumes it, ADR-022).
 *
 * The Matter id comes from, in order: `?matterId=` / `?filterValue=`; the `data` envelope (a URL-encoded form string whose `filterValue` or
 * `matterId` key carries it, as VisualHost's CardChrome sends it, or a legacy JSON `{ matterId }`); the hosting form's record id
 * (`getHostFormRecordId`, the shared Xrm walk). The configjson's `behavior.parentContextFilter` (attribute=sprk_matter,
 * parentContextKey=matterId, operator=eq) overlays the FetchXML at runtime (task 020 D-020-02). No business logic lives here.
 *
 * @see docs/guides/DATAGRID-CODE-PAGE-HOST-CONTRACT.md
 */
import * as React from 'react';
import { DataGridPageShell } from './DataGridPageShell';
import type { DataGridParentContext } from '../../hooks/useDataGridContext';
import { cleanGuid } from '../../utils/guid';
import { getHostFormRecordId } from '../../utils/xrmContext';

/**
 * Parse the Matter id from the URL with the multi-fallback Xrm.Page lookup.
 *
 * Also tolerates direct-launch URLs (`?matterId=...`), a JSON envelope for legacy callers, and falls back to the active parent Matter
 * form's record id via `Xrm.Page` / `Xrm.Utility.getPageContext` when neither URL path resolves. Returns `''` when none resolves.
 *
 * @param logLabel the page's name in the one `console.info` line, e.g. `"sprk_invoicespage"`.
 */
export function parseMatterId(logLabel: string): string {
  const params = new URLSearchParams(window.location.search);
  let id = params.get('matterId') ?? params.get('filterValue') ?? '';
  if (!id) {
    const raw = params.get('data');
    if (raw) {
      const inner = new URLSearchParams(raw);
      id = inner.get('filterValue') ?? inner.get('matterId') ?? '';
      if (!id) {
        try {
          const obj = JSON.parse(raw) as { matterId?: string } | null;
          if (obj?.matterId) id = obj.matterId;
          // eslint-disable-next-line no-restricted-syntax -- a non-JSON `data` envelope is not an error: the Xrm lookup below resolves the id
        } catch {
          /* graceful */
        }
      }
    }
  }
  if (!id) {
    // The hosting form's record id via the shared Xrm walk (task 081 round 4): legacy Xrm.Page id first, then
    // getPageContext().input.entityId.
    id = getHostFormRecordId() ?? '';
  }
  // eslint-disable-next-line no-console
  console.info(`[${logLabel}] parseMatterId resolved to:`, id);
  return cleanGuid(id);
}

/** The `parentContext` for a Matter id; `undefined` when the page was opened without one (the grid then runs unscoped). */
function buildMatterParentContext(logLabel: string): DataGridParentContext | undefined {
  const matterId = parseMatterId(logLabel);
  if (!matterId) return undefined;
  return {
    entityType: 'sprk_matter',
    id: matterId,
    name: '',
    matterId, // also expose under the configjson's parentContextKey
  } as DataGridParentContext;
}

export interface MatterDrillThroughPageProps {
  /** The `sprk_gridconfiguration` record id the page renders. */
  configId: string;
  /** The page's name in console diagnostics, e.g. `"sprk_invoicespage"`. */
  logLabel: string;
}

/** The matter-scoped drill-through grid; "back" closes the window. */
export const MatterDrillThroughPage: React.FC<MatterDrillThroughPageProps> = ({ configId, logLabel }) => (
  <DataGridPageShell
    configId={configId}
    parentContext={buildMatterParentContext(logLabel)}
    onBack={() => window.close()}
  />
);
