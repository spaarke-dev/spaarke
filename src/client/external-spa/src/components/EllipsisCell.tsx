import * as React from 'react';
import { makeStyles } from '@fluentui/react-components';

/**
 * EllipsisCell — the content of a host-drawn grid cell (`overrides.columnRenderers`), cut with an ellipsis when it does not
 * fit the column, with the FULL text available (spaarke-SPA-external-access-platform-r4 D-25, #2960).
 *
 * The shared grid ellipsises and tooltips the cells it draws itself (`truncateWithTooltip`, `TruncatedCellText`), but a cell
 * the host draws bypasses that, so a long value would overflow its fixed-width column. This is the host's equivalent: the
 * text is clipped with an ellipsis and carried whole in `title` (the native tooltip; the text is also in the DOM, so a screen
 * reader reads all of it). `children` replaces the drawn content (a badge) while `text` stays the full value.
 */
const useStyles = makeStyles({
  cell: {
    display: 'block',
    minWidth: 0,
    maxWidth: '100%',
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
  },
});

export const EllipsisCell: React.FC<{
  /** The full text of the cell. */
  text: string;
  /** The drawn content; defaults to `text`. */
  children?: React.ReactNode;
  'data-testid'?: string;
}> = ({ text, children, 'data-testid': testId }) => {
  const styles = useStyles();
  return (
    <span className={styles.cell} title={text} data-ellipsis-cell="" data-testid={testId}>
      {children ?? text}
    </span>
  );
};
