/**
 * formattedValue — read the server display label Dataverse attaches to a row as an OData annotation.
 *
 * Rows read through `Xrm.WebApi` (model-driven app hosts) carry labels as annotations on the row itself:
 *  - `{column}@OData.Community.Display.V1.FormattedValue` for an option set, two-option, money or date column;
 *  - `_{column}_value@OData.Community.Display.V1.FormattedValue` for a lookup (the lookup's raw value is the
 *    `_{column}_value` key, and its display name is that key's annotation).
 *
 * One reader for both forms so the DataGrid and `ColumnRendererService` agree on them. Pure; no host objects (ADR-012).
 */

/** The OData annotation suffix Dataverse appends to a column key to carry that value's display label. */
export const ODATA_FORMATTED_VALUE_SUFFIX = '@OData.Community.Display.V1.FormattedValue';

/** A non-blank string, or undefined. */
function labelText(candidate: unknown): string | undefined {
  return typeof candidate === 'string' && candidate.trim() ? candidate : undefined;
}

/**
 * The display label Dataverse attached to `row` for `column` as an OData annotation, or undefined when there is none.
 * Reads `{column}@…FormattedValue` first, then `_{column}_value@…FormattedValue` (the lookup form). A blank or
 * non-string annotation is no label.
 */
export function odataFormattedValueOf(row: Record<string, unknown>, column: string): string | undefined {
  return (
    labelText(row[`${column}${ODATA_FORMATTED_VALUE_SUFFIX}`]) ??
    labelText(row[`_${column}_value${ODATA_FORMATTED_VALUE_SUFFIX}`])
  );
}
