/**
 * Numbering pattern and scope (spaarke-ip-module-r1 task 044, FR-15, FR-27): how the next IP family's reference number is built. The
 * administrator edits the pattern and the scope of its sequence and sees an example as they type. Save sends them to
 * `PUT /api/ip/admin/numbering`; a pattern the BFF refuses comes back with its reason, shown as it is, and nothing is changed.
 *
 * The example is a display aid (`numberPreview.ts`); the BFF decides what is valid. A new pattern numbers the families created afterwards:
 * no existing number changes (the renumber screen is for that).
 */

import * as React from 'react';
import { Button, Field, Input, MessageBar, MessageBarBody, Radio, RadioGroup, Text, makeStyles, tokens } from '@fluentui/react-components';
import { NUMBER_SCOPES, type IpAdminApi, type NumberScope, type NumberingSetting } from '../services/ipAdminApi';
import { previewNumber } from '../services/numberPreview';
import { failureText } from './failureText';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM, padding: tokens.spacingHorizontalL, maxWidth: '720px' },
  muted: { color: tokens.colorNeutralForeground3 },
  example: {
    padding: tokens.spacingVerticalS,
    backgroundColor: tokens.colorNeutralBackground3,
    borderRadius: tokens.borderRadiusMedium,
    fontFamily: tokens.fontFamilyMonospace,
  },
  actions: { display: 'flex', gap: tokens.spacingHorizontalS },
});

const SCOPE_LABEL: Record<NumberScope, string> = {
  firm: 'Firm: one sequence for every family',
  client: 'Client: one sequence per client (needs {client})',
  type: 'IP type: one sequence per IP type (needs {type})',
};

export interface NumberingPanelProps {
  api: IpAdminApi;
  /** What the gate read; the panel starts from it. */
  initial: NumberingSetting;
  /** Today's date, for the example's year (tests pass a fixed one). */
  now?: Date;
}

export const NumberingPanel: React.FC<NumberingPanelProps> = ({ api, initial, now }) => {
  const s = useStyles();
  const [saved, setSaved] = React.useState<NumberingSetting>(initial);
  const [pattern, setPattern] = React.useState(initial.pattern ?? '');
  const [scope, setScope] = React.useState<NumberScope>(initial.scope ?? 'firm');
  const [busy, setBusy] = React.useState(false);
  const [message, setMessage] = React.useState<{ intent: 'success' | 'error'; text: string } | null>(null);

  const example = previewNumber(pattern, scope, now);
  const dirty = pattern.trim() !== (saved.pattern ?? '') || scope !== (saved.scope ?? 'firm');

  const save = async () => {
    setBusy(true);
    setMessage(null);
    const result = await api.setNumbering(pattern.trim(), scope);
    setBusy(false);
    if (!result.ok) {
      setMessage({ intent: 'error', text: failureText(result.failure, 'change the numbering') });
      return;
    }
    setSaved(result.value);
    setPattern(result.value.pattern ?? pattern.trim());
    setScope(result.value.scope ?? scope);
    setMessage({ intent: 'success', text: 'Saved. Families created from now on are numbered with this pattern. Existing numbers are unchanged.' });
  };

  return (
    <div className={s.root} data-testid="numbering-panel">
      <Text className={s.muted}>
        The pattern builds the reference number of each new IP family. Use {'{client}'}, {'{type}'}, {'{yy}'}, {'{yyyy}'} and exactly one {'{seq:n}'}
        (n digits, 1 to 9), plus any text. Example: {'{client}-{type}{yyyy}-{seq:4}'}.
      </Text>
      {saved.problem && (
        <MessageBar intent="warning" data-testid="numbering-stored-problem">
          <MessageBarBody>The saved pattern is not valid, so new families cannot be numbered until you save a valid one: {saved.problem}</MessageBarBody>
        </MessageBar>
      )}
      <Field label="Pattern">
        <Input value={pattern} onChange={(_, d) => setPattern(d.value)} disabled={busy} data-testid="numbering-pattern" />
      </Field>
      <Field label="Sequence runs per">
        <RadioGroup value={scope} onChange={(_, d) => setScope(d.value as NumberScope)} disabled={busy} layout="vertical">
          {NUMBER_SCOPES.map(value => (
            <Radio key={value} value={value} label={SCOPE_LABEL[value]} />
          ))}
        </RadioGroup>
      </Field>
      <Field label="Example (the 12th family of client ACME, an IP type letter P)">
        <div className={s.example} data-testid="numbering-example">
          {example.ok ? example.example : example.reason}
        </div>
      </Field>
      {message && (
        <MessageBar intent={message.intent} data-testid={`numbering-${message.intent}`}>
          <MessageBarBody>{message.text}</MessageBarBody>
        </MessageBar>
      )}
      <div className={s.actions}>
        <Button appearance="primary" onClick={() => void save()} disabled={!dirty || busy || pattern.trim().length === 0} data-testid="numbering-save">
          {busy ? 'Saving…' : 'Save'}
        </Button>
        <Button onClick={() => { setPattern(saved.pattern ?? ''); setScope(saved.scope ?? 'firm'); setMessage(null); }} disabled={!dirty || busy}>
          Reset
        </Button>
      </div>
    </div>
  );
};
