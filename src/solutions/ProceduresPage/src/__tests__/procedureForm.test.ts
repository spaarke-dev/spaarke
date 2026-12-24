/**
 * The New / Edit Procedure form (#4532): a server message leaves its field once that field changes, and a picker that opens the host's
 * lookup pane does not promise typing. The suite runs in a node environment (no DOM), so the change handlers are read as source.
 */

import * as fs from 'fs';
import * as path from 'path';
import * as React from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { ProcedureFormModal, type ProcedureFormModalProps } from '../components/ProcedureFormModal';
import { fieldMessage, fieldsAnsweredBy, standingErrors } from '../services/procedureActions';
import type { FieldError } from '../services/procedureApi';
import { EMPTY_PROCEDURE_FORM } from '../services/procedureForm';

type Props = Record<string, unknown> & { children?: React.ReactNode };

jest.mock('@spaarke/ui-components', () => {
  const R = jest.requireActual('react');
  return {
    FormModal: ({ children }: Props) => R.createElement('div', null, children),
    DataverseLookupField: ({ label, placeholder }: Props) => R.createElement('span', { 'data-lookup': label }, placeholder),
  };
});

const error = (field: string, message: string): FieldError => ({ policyId: null, rule: null, field, message, reason: null });
const FIRM = 'A Rate card Procedure always names its firm.';
const errors = [error('firmId', FIRM), error('Name', 'name may not be blank')];

describe('the messages of the last answer', () => {
  it('a changed field loses its message, whatever the case of its name; the others keep theirs', () => {
    const left = standingErrors(errors, ['firmId', 'name']);
    expect(left).toEqual([]);
    expect(fieldMessage(standingErrors(errors, ['firmId']), 'firmId')).toBeUndefined();
    expect(fieldMessage(standingErrors(errors, ['firmId']), 'name')).toBe('name may not be blank');
  });

  it.each(['type', 'appliesTo'])('a new %s drops the firm message too: whether a firm is needed depends on it', key => {
    const left = standingErrors([...errors, error(key, 'choose another')], fieldsAnsweredBy(key));
    expect(left.map(e => e.field)).toEqual(['Name']);
  });

  it.each(['name', 'firmFacingName', 'notes'])('a new %s leaves the firm message', key => {
    expect(fieldMessage(standingErrors(errors, fieldsAnsweredBy(key)), 'firmId')).toBe(FIRM);
  });

  it('with nothing changed every message stands', () => {
    expect(standingErrors(errors, [])).toEqual(errors);
  });
});

describe('the form', () => {
  const render = (overrides: Partial<ProcedureFormModalProps> = {}) =>
    renderToStaticMarkup(
      React.createElement(ProcedureFormModal, {
        open: true, mode: 'create', initial: EMPTY_PROCEDURE_FORM, initialNames: {}, busy: false, fieldErrors: errors, notice: null,
        lookups: { searchFirms: async () => [], searchContacts: async () => [], names: async () => ({}) },
        onClose: () => undefined, onSubmit: () => undefined,
        ...overrides,
      })
    );

  it('shows each message of the answer at its field', () => {
    const html = render();
    expect(html).toContain(FIRM);
    expect(html).toContain('name may not be blank');
  });

  it('promises typing only where the picker takes it', () => {
    expect(render().match(/two letters or more/g)).toHaveLength(4);
    const pane = render({
      lookups: {
        navigationService: {} as never, searchFirms: async () => [], searchContacts: async () => [], names: async () => ({}),
      },
    });
    expect(pane).not.toContain('two letters or more');
    expect(pane.match(/Choose a firm/g)).toHaveLength(2);
    expect(pane.match(/Choose a contact/g)).toHaveLength(2);
  });

  it('every picker and input reports its change, through the rule above', () => {
    const code = fs.readFileSync(path.join(__dirname, '../components/ProcedureFormModal.tsx'), 'utf8');
    const handlers = [...code.matchAll(/(?:onChange|onOptionSelect)=\{(.+)\}/g)].map(m => m[1]);
    expect(handlers).toHaveLength(9);
    for (const h of handlers) expect(h).toMatch(/pick\('\w+Id', set\w+\)|set\('\w+', d\.\w+\)/);
    for (const id of ['firmId', 'issuedById', 'externalContactId', 'internalContactId']) expect(code).toContain(`pick('${id}'`);
    expect(code).toContain('touch(...fieldsAnsweredBy(key))');
  });
});
