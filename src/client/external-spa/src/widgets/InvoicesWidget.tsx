/**
 * InvoicesWidget — outside-counsel "Invoices" widget (task 016). The grid is a thin
 * `createGridWidgetBody(configId)` binding — see `GridWidgetBody.tsx` for the shared
 * implementation. Backed by the "Outside Counsel — Invoices (external widget)"
 * `sprk_gridconfiguration` record and the "invoices" BFF module (entity `sprk_invoice`, Tier-2
 * predicate = the caller's accessible-project set matched against `sprk_invoice.sprk_project`).
 *
 * ebilling-r1 task 051 (FR-18, FR-45), SPA-r4 task 010: "Submit invoice" is a command in the grid's own toolbar (the
 * shared grid's generic `hostCommands` slot), not a separate button above it. It is passed only when the server's own
 * answer says the caller can submit somewhere: at least one GET /api/v1/external/me entry says `canSubmitInvoice: true`
 * (issues 3576 and 3159; `callerMaySubmitInvoices` in `record/recordAccess.ts`). The BFF sends the flag only with eBilling on and
 * computes it with the submit route's own checks: its Workforce-role ceiling, then not a systemuser (it submits from the
 * internal workspace), Read and Create on the record, and at least one firm. So a workforce contact whose role may submit
 * gets the command, on either plane. False, null or absent everywhere: no command. The gate is a convenience only; the
 * server re-checks every submission. That is one cheap /me read on mount, never a list read. Navigation comes from the
 * `onNavigate` prop the router-owning host hands the body (App.tsx -> WorkspaceHomePage), so this file imports no
 * router API (the arch guard refuses router-named imports outside App.tsx); without the prop (a test, a surface with no
 * router) the command is simply not offered. The grid binding below is exactly as SPA-r3 left it.
 */
import * as React from 'react';
import { AddRegular } from '@fluentui/react-icons';
import { callerMaySubmitInvoices } from '../components/record/recordAccess';
import { REVIEW_DETAIL_COLUMN, reviewDetailCellText } from '../components/record/reviewDetail';
import { useCallerContext } from '../hooks/useCallerContext';
import { INVOICE_SUBMIT_PATH } from '../pages/invoiceSubmitLink';
import type { WidgetBodyComponent } from '../registry/PlaceholderWidgetBody';
import { createGridWidgetBody, type GridHostCommands, type GridOverrides } from './GridWidgetBody';

const CONFIG_ID = '3ff4102c-1092-f111-b8dc-7ced8ddc4a05';

/**
 * R4 task 020 (FR-11, 082c): the "Review detail" cell. The column itself is added to the grid configuration (live
 * `sprk_gridconfiguration` 3ff4102c, task 028); until it is there this renderer is never called. The cell shows text only
 * while the row's raw `statuscode` is 1 (In Review): the one gate in `record/reviewDetail.ts`, read from the same row.
 * A module constant, so the grid's resolved configuration is not rebuilt on every render.
 */
export const INVOICE_GRID_OVERRIDES: GridOverrides = {
  columnRenderers: {
    [REVIEW_DETAIL_COLUMN]: (_value, row) => reviewDetailCellText(row),
  },
};

const InvoicesGridBody = createGridWidgetBody(CONFIG_ID, INVOICE_GRID_OVERRIDES);

/** The id of the toolbar command (stable: it is also what the grid reports to `onCommandInvoke`). */
export const SUBMIT_INVOICE_COMMAND_ID = 'submit-invoice';

export const InvoicesWidgetBody: WidgetBodyComponent = props => {
  const { onNavigate } = props;
  // Read only when there is somewhere to navigate. A failed read leaves the context null: no command (the safe default;
  // the submission page itself still works from a direct link and the server decides).
  const me = useCallerContext(onNavigate !== undefined);
  // The BFF's own answer (`canSubmitInvoice` on any /me entry, sent only when eBilling is on, FR-45); unknown is no.
  const canSubmit = onNavigate !== undefined && callerMaySubmitInvoices(me);

  const hostCommands = React.useMemo<GridHostCommands>(
    () =>
      canSubmit
        ? [
            {
              id: SUBMIT_INVOICE_COMMAND_ID,
              label: 'Submit invoice',
              icon: <AddRegular />,
              onInvoke: () => onNavigate?.(INVOICE_SUBMIT_PATH),
            },
          ]
        : undefined,
    [canSubmit, onNavigate]
  );

  return <InvoicesGridBody {...props} hostCommands={hostCommands} />;
};

export default InvoicesWidgetBody;
