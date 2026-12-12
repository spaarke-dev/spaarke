/**
 * An email-composer action lists its own fields (the Addressee firm) BEFORE To, Subject and Message, in every view of it
 * (owner 2026-12-02): the locked review (a pinned failed send) and the read-only summaries (`describeValues`: Confirm, the
 * recorded replay). Must-not-fire: an action without `composer: "email"` keeps the plan's parameter order.
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { emptyDraft } from '../decisionDraft';
import { describeValues } from '../decisionDisplay';
import { DecisionItemContext } from '../decisionItemContext';
import type { DecisionItemContextValue } from '../decisionItemContext';
import { splitEmailParameters } from '../emailActionParameters';
import type { DecisionAction } from '../decisionWizardTypes';
import { ParameterFields } from '../steps/ParameterFields';
import { sendInquiry } from '../__fixtures__/decisionWizardFixtures';

const composerInquiry: DecisionAction = { ...sendInquiry, composer: 'email' };

function renderFields(action: DecisionAction, locked: boolean) {
  const value = {
    item: { core: { name: 'Matter' } },
    plan: { actions: [action], nextSteps: [] },
    draft: emptyDraft('review'),
    update: jest.fn(),
    locked,
    lockedBy: null,
    lookup: null,
    openLookup: null,
  } as unknown as DecisionItemContextValue;
  return render(
    <FluentProvider theme={webLightTheme}>
      <DecisionItemContext.Provider value={value}>
        <ParameterFields action={action} scope="action:send-budget-inquiry" />
      </DecisionItemContext.Provider>
    </FluentProvider>
  );
}

const fieldOrder = (codes: string[]): string[] => {
  const ids = Array.from(screen.getByTestId('parameter-fields').querySelectorAll('[data-testid^="field-"]')).map(e =>
    (e.getAttribute('data-testid') ?? '').replace('field-', '')
  );
  return ids.filter(id => codes.includes(id));
};

const CODES = ['to', 'subject', 'body', 'outsideFirm'];

describe('email action parameter order', () => {
  it('a LOCKED composer action shows the Addressee firm before To (F4)', () => {
    renderFields(composerInquiry, true);
    expect(fieldOrder(CODES)).toEqual(['outsideFirm', 'to', 'subject', 'body']);
  });

  it('must-not-fire: a locked action without a composer keeps the plan order', () => {
    renderFields(sendInquiry, true);
    expect(fieldOrder(CODES)).toEqual(['to', 'subject', 'body', 'outsideFirm']);
  });

  it('describeValues lists the Addressee firm before To, Subject and Message for a composer action (K1)', () => {
    const values = { to: 'a@firm.example', subject: 'S', body: 'B', outsideFirm: 'firm-id' };
    const rows = describeValues(composerInquiry, values, code => (code === 'outsideFirm' ? 'Acme LLP' : null));
    expect(rows.map(r => r.label)).toEqual(['Addressee firm', 'To', 'Subject', 'Message']);
    expect(rows[0].text).toBe('Acme LLP');
  });

  it('must-not-fire: describeValues keeps the plan order for an action without a composer', () => {
    const values = { to: 'a@firm.example', subject: 'S', body: 'B', outsideFirm: 'firm-id' };
    const rows = describeValues(sendInquiry, values, () => 'Acme LLP');
    expect(rows.map(r => r.label)).toEqual(['To', 'Subject', 'Message', 'Addressee firm']);
  });

  it('splitEmailParameters keeps Cc and Bcc with the composer fields', () => {
    const withCopies: DecisionAction = {
      ...composerInquiry,
      parameters: [
        ...sendInquiry.parameters,
        { code: 'cc', label: 'Cc', kind: 'Text', required: false },
        { code: 'bcc', label: 'Bcc', kind: 'Text', required: false },
      ],
    };
    const { own, composer } = splitEmailParameters(withCopies);
    expect(own.map(p => p.code)).toEqual(['outsideFirm']);
    expect(composer.map(p => p.code)).toEqual(['to', 'subject', 'body', 'cc', 'bcc']);
  });
});
