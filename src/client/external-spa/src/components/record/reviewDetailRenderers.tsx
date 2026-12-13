/**
 * reviewDetailRenderers — the shared grid's host renderer for the invoice Review detail column (`overrides.columnRenderers`).
 *
 * Split from `reviewDetail.ts` (the pure gate) because it draws a React node. The ONE renderer both Invoices grids hand the
 * grid (the workspace Invoices widget and the record's Invoices list), so neither draws the column on its own. A host-drawn
 * cell bypasses the grid's own ellipsis and tooltip, so the label is returned in the grid's own `TruncatedCellText`: cut with an ellipsis at the
 * column width, with the full text in a themed tooltip when cut ("Waiting for the firm to be confirmed" is the longest). A row the gate blanks
 * (not In Review, unknown value, or In Review with no detail) renders nothing, exactly as before.
 *
 * A module constant, so a grid's resolved configuration is not rebuilt on every render.
 */
import { TruncatedCellText } from '@spaarke/ui-components/components/DataGrid/TruncatedCellText';
import { REVIEW_DETAIL_COLUMN, reviewDetailCellText } from './reviewDetail';

export const REVIEW_DETAIL_COLUMN_RENDERERS = {
  [REVIEW_DETAIL_COLUMN]: (_value: unknown, row: Readonly<Record<string, unknown>>) => {
    const text = reviewDetailCellText(row);
    return text ? (
      <div data-testid="invoice-review-detail">
        <TruncatedCellText text={text} />
      </div>
    ) : (
      ''
    );
  },
};
