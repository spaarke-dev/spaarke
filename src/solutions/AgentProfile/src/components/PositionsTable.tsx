/** A read-only table of positions (topic, side, text and where each comes from). */

import * as React from 'react';
import { Badge, Table, TableBody, TableCell, TableCellLayout, TableHeader, TableHeaderCell, TableRow, makeStyles, tokens } from '@fluentui/react-components';
import { LockClosedRegular } from '@fluentui/react-icons';
import type { LayerKind, ProfilePosition } from '../services/profileApi';
import { label, sideLabel } from '../services/profileModel';

const useStyles = makeStyles({
  text: {
    whiteSpace: 'normal',
    overflowWrap: 'anywhere',
  },
  lock: {
    marginLeft: tokens.spacingHorizontalXS,
    verticalAlign: 'middle',
  },
});

export interface PositionsTableProps {
  positions: ProfilePosition[] | null | undefined;
  /** The table's accessible name. */
  caption: string;
  /** Show the layer each position comes from (the compiled profile). */
  showSource?: boolean;
  /** A note per position (its change against the firm), keyed `topicId|side`. */
  notes?: Readonly<Record<string, string>>;
}

export const positionKey = (topicId: string, side: string): string => `${topicId}|${side}`;

export const PositionsTable: React.FC<PositionsTableProps> = ({ positions, caption, showSource = false, notes }) => {
  const s = useStyles();
  const rows = positions ?? [];
  if (rows.length === 0) return <p>No positions.</p>;
  return (
    <Table aria-label={caption} size="small">
      <TableHeader>
        <TableRow>
          <TableHeaderCell>Topic</TableHeaderCell>
          <TableHeaderCell>Side</TableHeaderCell>
          <TableHeaderCell>Position</TableHeaderCell>
          {showSource && <TableHeaderCell>From</TableHeaderCell>}
          {notes && <TableHeaderCell>Against the firm</TableHeaderCell>}
        </TableRow>
      </TableHeader>
      <TableBody>
        {rows.map(p => (
          <TableRow key={positionKey(p.topicId, p.onBehalfOf)}>
            <TableCell>
              <TableCellLayout>
                {p.topicId}
                {p.locked && <LockClosedRegular className={s.lock} aria-label="Locked by the firm" />}
              </TableCellLayout>
            </TableCell>
            <TableCell>{sideLabel(p.onBehalfOf)}</TableCell>
            <TableCell className={s.text}>{p.text}</TableCell>
            {showSource && (
              <TableCell>
                <Badge appearance="outline">{label(p.source as LayerKind)}</Badge>
              </TableCell>
            )}
            {notes && <TableCell>{notes[positionKey(p.topicId, p.onBehalfOf)] ?? ''}</TableCell>}
          </TableRow>
        ))}
      </TableBody>
    </Table>
  );
};
