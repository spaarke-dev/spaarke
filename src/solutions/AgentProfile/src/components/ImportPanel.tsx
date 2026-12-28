/** Imports the `## House positions` of a legal-profile.md into the person layer: paste the text or choose the file, pick a side, then import. One-way (D-A15). */

import * as React from 'react';
import { Button, Field, Select, Text, Textarea, makeStyles, tokens } from '@fluentui/react-components';
import type { ImportInfo } from '../services/profileApi';
import { SIDES, sideLabel } from '../services/profileModel';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM },
  hint: { color: tokens.colorNeutralForeground3 },
  actions: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center', flexWrap: 'wrap' },
  list: { margin: 0, paddingLeft: tokens.spacingHorizontalL },
});

export interface ImportPanelProps {
  busy: boolean;
  /** What the last import read (written or refused), or null. */
  result: { info: ImportInfo; written: boolean } | null;
  onImport: (markdown: string, side: string) => void;
}

export const ImportPanel: React.FC<ImportPanelProps> = ({ busy, result, onImport }) => {
  const s = useStyles();
  const [markdown, setMarkdown] = React.useState('');
  const [side, setSide] = React.useState(SIDES[0]);
  const [fileError, setFileError] = React.useState<string | null>(null);

  const onFile = async (e: React.ChangeEvent<HTMLInputElement>) => {
    const file = e.target.files?.[0];
    if (!file) return;
    try {
      setMarkdown(await file.text());
      setFileError(null);
    } catch {
      setFileError('The file could not be read.');
    }
  };

  return (
    <section className={s.root} aria-labelledby="import-heading">
      <Text as="h2" size={500} weight="semibold" id="import-heading">
        Import legal-profile.md
      </Text>
      <Text className={s.hint}>
        Reads the "House positions" section, one position per line, into your person layer as a new version. Positions for the same topic and side are
        replaced; your other positions stay. The import is one-way: this page never writes the file back.
      </Text>
      <Field label="Choose a file">
        <input type="file" accept=".md,.markdown,.txt,text/markdown,text/plain" onChange={onFile} aria-label="Choose a legal-profile.md file" />
      </Field>
      {fileError && <Text role="alert">{fileError}</Text>}
      <Field label="Or paste the text">
        <Textarea value={markdown} onChange={(_, d) => setMarkdown(d.value)} resize="vertical" rows={10} />
      </Field>
      <Field label="Import the positions for this side">
        <Select value={side} onChange={(_, d) => setSide(d.value)}>
          {SIDES.map(x => (
            <option key={x} value={x}>
              {sideLabel(x)}
            </option>
          ))}
        </Select>
      </Field>
      <div className={s.actions}>
        <Button appearance="primary" disabled={busy || markdown.trim().length === 0} onClick={() => onImport(markdown, side)}>
          Import
        </Button>
      </div>

      {result && (
        <div role="status" data-testid="import-result">
          <Text as="h3" size={400} weight="semibold">
            {result.written ? 'Imported' : 'Not imported'}
          </Text>
          <ul className={s.list} aria-label="Import counts">
            <li>Positions read: {result.info.positionsRead}</li>
            <li>Lines not mapped: {result.info.unmappedCount}</li>
            {result.info.duplicateTopics && result.info.duplicateTopics.length > 0 && (
              <li>Topics stated more than once (the last line was used): {result.info.duplicateTopics.join(', ')}</li>
            )}
          </ul>
          {result.info.unmapped.length > 0 && (
            <>
              <Text>Lines not mapped (place these by hand):</Text>
              <ul className={s.list} aria-label="Unmapped lines">
                {result.info.unmapped.map((line, i) => (
                  <li key={`${i}-${line}`}>{line}</li>
                ))}
              </ul>
              {result.info.unmappedCount > result.info.unmapped.length && (
                <Text className={s.hint}>Showing the first {result.info.unmapped.length} of {result.info.unmappedCount}.</Text>
              )}
            </>
          )}
        </div>
      )}
    </section>
  );
};
