/** The stored versions of each layer the caller can edit, with rollback to a listed version. Rolling back writes a new version, so nothing is lost. */

import * as React from 'react';
import { Badge, Button, Table, TableBody, TableCell, TableHeader, TableHeaderCell, TableRow, Text, makeStyles, tokens } from '@fluentui/react-components';
import { ArrowUndoRegular } from '@fluentui/react-icons';
import type { EditableKind, EditableLayer } from '../services/profileApi';
import { label } from '../services/profileModel';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM },
  hint: { color: tokens.colorNeutralForeground3 },
});

const formatDate = (iso: string | null): string => {
  if (!iso) return '';
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? '' : d.toLocaleString();
};

export interface VersionsPanelProps {
  layers: EditableLayer[];
  busy: boolean;
  onRollback: (kind: EditableKind, versionId: string, versionNumber: number) => void;
}

export const VersionsPanel: React.FC<VersionsPanelProps> = ({ layers, busy, onRollback }) => {
  const s = useStyles();
  return (
    <section className={s.root} aria-labelledby="versions-heading">
      <Text as="h2" size={500} weight="semibold" id="versions-heading">
        Versions
      </Text>
      <Text className={s.hint}>Rolling back copies an earlier version into a new version. The history is kept.</Text>
      {layers.map(l => (
        <div key={l.layer} className={s.root}>
          <Text as="h3" size={400} weight="semibold">
            {label(l.layer)} layer
          </Text>
          {l.versions.length === 0 ? (
            <Text>No versions yet.</Text>
          ) : (
            <Table aria-label={`${label(l.layer)} layer versions`} size="small">
              <TableHeader>
                <TableRow>
                  <TableHeaderCell>Version</TableHeaderCell>
                  <TableHeaderCell>Saved</TableHeaderCell>
                  <TableHeaderCell>Model tier</TableHeaderCell>
                  <TableHeaderCell>Status</TableHeaderCell>
                  <TableHeaderCell>Action</TableHeaderCell>
                </TableRow>
              </TableHeader>
              <TableBody>
                {l.versions.map(v => (
                  <TableRow key={v.versionId}>
                    <TableCell>{v.versionNumber}</TableCell>
                    <TableCell>{formatDate(v.createdOn)}</TableCell>
                    <TableCell>{v.modelTier ?? ''}</TableCell>
                    <TableCell>{v.active ? <Badge color="success">In force</Badge> : null}</TableCell>
                    <TableCell>
                      {l.editable && !v.active && (
                        <Button
                          size="small"
                          icon={<ArrowUndoRegular />}
                          disabled={busy}
                          aria-label={`Roll back the ${label(l.layer).toLowerCase()} layer to version ${v.versionNumber}`}
                          onClick={() => onRollback(l.layer, v.versionId, v.versionNumber)}
                        >
                          Roll back
                        </Button>
                      )}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          )}
          {l.versionsTruncated && <Text className={s.hint}>Older versions exist that are not listed.</Text>}
          {!l.editable && <Text className={s.hint}>This layer is read-only for you, so it cannot be rolled back.</Text>}
        </div>
      ))}
    </section>
  );
};
