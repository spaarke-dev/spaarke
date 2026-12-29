/**
 * Task 405h (spaarke-rules-engine-r1), slice 5: in the pane the Base Date is read-only on an engine event
 * (sprk_source = 5), and on a record whose origin was not read.
 *
 * The record is loaded the way the pane loads it (`loadEventHeader`, the answer limited to the selected columns) and
 * rendered by the real section and field renderers. Server rendering, so this runs in the pane's node harness.
 */
import * as React from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { loadEventHeader } from '../../../services/eventService';
import type { ISectionConfig } from '../../../types/FormConfig';
import * as fieldRenderer from '../FieldRenderer';
import { SectionRenderer } from '../SectionRenderer';

// The BFF write seam (MSAL) is not part of a load; mocked as in the services' tests.
jest.mock('../../../services/childRecordWrites', () => ({ refileEventThroughBff: jest.fn() }));

const ID = '0a1b2c3d-0000-4000-8000-000000000001';
const DATES: ISectionConfig = {
  id: 'dates',
  title: 'Dates',
  fields: [
    { name: 'sprk_basedate', type: 'date', label: 'Base Date' },
    { name: 'sprk_duedate', type: 'date', label: 'Due Date' },
    { name: 'sprk_completeddate', type: 'date', label: 'Completed Date' },
  ],
};

/** `loadEventHeader` over a stored row: the answer carries only the columns the pane asked for. */
async function loaded(row: Record<string, unknown>): Promise<Record<string, unknown>> {
  const retrieveRecord = jest.fn(async (_entity: string, _id: string, options: string) => {
    const selected = options.replace('?$select=', '').split(',');
    return Object.fromEntries(Object.entries(row).filter(([column]) => selected.includes(column)));
  });
  (globalThis as unknown as { window: unknown }).window = { parent: { Xrm: { WebApi: { retrieveRecord } } } };
  const result = await loadEventHeader(ID);
  delete (globalThis as unknown as { window?: unknown }).window;
  return result.event as unknown as Record<string, unknown>;
}

function render(values: Record<string, unknown>, disabled = false) {
  const onChange = jest.fn();
  const spy = jest.spyOn(fieldRenderer, 'FieldRenderer');
  const markup = renderToStaticMarkup(
    React.createElement(SectionRenderer, {
      config: DATES,
      values,
      onChange,
      disabled,
      metadata: new Map(),
      flatMode: true,
    })
  );
  const readOnly: Record<string, boolean> = {};
  for (const input of markup.match(/<input[^>]*>/g) ?? []) {
    const label = /aria-label="([^"]*)"/.exec(input)?.[1];
    if (label) readOnly[label] = /\sdisabled=""/.test(input);
  }
  const changeHandlers = Object.fromEntries(
    spy.mock.calls.map(([props]) => [props.config.name, props.onChange] as const)
  );
  spy.mockRestore();
  return { readOnly, changeHandlers, onChange };
}

const EDITABLE = { 'Base Date': false, 'Due Date': false, 'Completed Date': false };
const ENGINE_LOCKED = { 'Base Date': true, 'Due Date': false, 'Completed Date': false };

describe('Event side pane: the Base Date on an engine event', () => {
  it('is read-only on an engine event, and the other fields are not', async () => {
    const record = await loaded({ sprk_eventid: ID, sprk_source: 5 });

    expect(render(record).readOnly).toEqual(ENGINE_LOCKED);
  });

  it.each([0, 1, null])('is editable when the origin is %s', async source => {
    const record = await loaded({ sprk_eventid: ID, sprk_source: source });

    expect(render(record).readOnly).toEqual(EDITABLE);
  });

  it('is read-only when the answer does not carry the origin', async () => {
    const record = await loaded({ sprk_eventid: ID });

    expect(render(record).readOnly).toEqual(ENGINE_LOCKED);
  });

  it('is read-only before the record is loaded', () => {
    expect(render({}).readOnly).toEqual(ENGINE_LOCKED);
  });

  it('takes no value while read-only, so none is saved', async () => {
    const { changeHandlers, onChange } = render(await loaded({ sprk_eventid: ID, sprk_source: 5 }));

    changeHandlers.sprk_basedate('sprk_basedate', '2027-01-04');
    expect(onChange).not.toHaveBeenCalled();

    changeHandlers.sprk_duedate('sprk_duedate', '2027-02-01');
    expect(onChange.mock.calls).toEqual([['sprk_duedate', '2027-02-01']]);
  });

  it("takes the value on a person's event", async () => {
    const { changeHandlers, onChange } = render(await loaded({ sprk_eventid: ID, sprk_source: 1 }));

    changeHandlers.sprk_basedate('sprk_basedate', '2027-01-04');

    expect(onChange.mock.calls).toEqual([['sprk_basedate', '2027-01-04']]);
  });

  it('keeps every field read-only when the whole form is', async () => {
    const record = await loaded({ sprk_eventid: ID, sprk_source: 1 });

    expect(render(record, true).readOnly).toEqual({ 'Base Date': true, 'Due Date': true, 'Completed Date': true });
  });
});
