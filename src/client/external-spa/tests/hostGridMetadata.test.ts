/**
 * R4 D-25 (#2960): the host-supplied column metadata of the record Events list and the invoice Files list.
 *
 * Those two lists' rows are route DTOs, not Dataverse tables, and `sprk_event` / `sprk_storedfile` have no external module, so
 * `gridDataverseClient.retrieveEntityMetadata` answers them from `api/hostGridMetadata.ts` (typed against the DTOs with
 * `satisfies`, so a renamed field stops compiling) and never asks the BFF. This test pins the other half: every column a
 * committed grid configuration lays out is described, the primary id and name are the grid's row key and name link, the
 * status and priority option sets ARE the existing label maps, and a Dataverse entity is not answered here.
 * Each must-fire has a must-not-fire pair.
 */
import { afterEach, describe, expect, it, vi } from 'vitest';
import { readFileSync } from 'node:fs';
import * as path from 'node:path';
import { EVENT_GRID_ENTITY, INVOICE_FILE_GRID_ENTITY, hostGridMetadataFor } from '../src/api/hostGridMetadata';
import { EVENT_PRIORITY_OPTIONS, EVENT_STATUS_LABELS } from '../src/components/events/eventFields';
import { EVENTS_GRID_FILE, FILES_GRID_FILE } from './documentsGridHarness';

/** The layout cells (in order) of a committed configuration, read from its own layoutXml. */
function layoutCells(file: { configJson: Record<string, unknown> }): string[] {
  const xml = (file.configJson.source as { layoutXml: string }).layoutXml;
  return Array.from(xml.matchAll(/<cell name="([^"]+)"/g)).map(m => m[1]);
}

describe('every configured column is described by the host metadata', () => {
  it.each([
    ['Events', EVENTS_GRID_FILE, EVENT_GRID_ENTITY],
    ['Files', FILES_GRID_FILE, INVOICE_FILE_GRID_ENTITY],
  ])('%s: each layout cell exists in the supplied definition', (_name, file, entity) => {
    expect(file.entity).toBe(entity);
    const metadata = hostGridMetadataFor(entity);
    expect(metadata).toBeDefined();
    const cells = layoutCells(file);
    expect(cells.length).toBeGreaterThan(0);
    for (const cell of cells) {
      expect(Object.keys(metadata!.attributes), `column ${cell} is not described`).toContain(cell);
    }
    // The FetchXML names only described members too (the row is never run, but it must describe the same DTO).
    const fetchXml = (file.configJson.source as { fetchXml: string }).fetchXml;
    for (const m of fetchXml.matchAll(/(?:attribute name|order attribute)='([^']+)'/g)) {
      expect(Object.keys(metadata!.attributes), `FetchXML names ${m[1]}`).toContain(m[1]);
    }
  });

  it('must-fire: a column the definition does not describe is caught by the same check', () => {
    const metadata = hostGridMetadataFor(EVENT_GRID_ENTITY)!;
    expect(Object.keys(metadata.attributes)).not.toContain('sprk_notadtocolumn');
    expect(Object.keys(metadata.attributes)).not.toContain('scanStatus');
  });

  it('the primary id and name are the grid row key and the name link column (the first layout cell)', () => {
    const events = hostGridMetadataFor(EVENT_GRID_ENTITY)!;
    expect(events.primaryIdAttribute).toBe('sprk_eventid');
    expect(events.primaryNameAttribute).toBe('sprk_name');
    expect(layoutCells(EVENTS_GRID_FILE)[0]).toBe(events.primaryNameAttribute);
    expect(events.attributes.sprk_eventid.isPrimaryId).toBe(true);
    expect(events.attributes.sprk_name.isPrimaryName).toBe(true);

    const files = hostGridMetadataFor(INVOICE_FILE_GRID_ENTITY)!;
    expect(files.primaryIdAttribute).toBe('id');
    expect(files.primaryNameAttribute).toBe('fileName');
    expect(layoutCells(FILES_GRID_FILE)[0]).toBe(files.primaryNameAttribute);
    expect(files.attributes.id.isPrimaryId).toBe(true);
    expect(files.attributes.fileName.isPrimaryName).toBe(true);
    // Must-not-fire: no other attribute claims to be the primary id or name.
    expect(
      Object.entries(events.attributes)
        .filter(([, a]) => a.isPrimaryId)
        .map(([k]) => k)
    ).toEqual(['sprk_eventid']);
    expect(
      Object.entries(files.attributes)
        .filter(([, a]) => a.isPrimaryName)
        .map(([k]) => k)
    ).toEqual(['fileName']);
  });
});

describe('the option sets are the existing label maps, not copies', () => {
  it('Status carries exactly EVENT_STATUS_LABELS and Priority exactly EVENT_PRIORITY_OPTIONS', () => {
    const attributes = hostGridMetadataFor(EVENT_GRID_ENTITY)!.attributes;
    expect(attributes.sprk_status.optionSet).toEqual(
      Object.entries(EVENT_STATUS_LABELS).map(([value, label]) => ({ value: Number(value), label }))
    );
    expect(attributes.sprk_priority.optionSet).toEqual(
      EVENT_PRIORITY_OPTIONS.map(o => ({ value: o.value, label: o.label }))
    );
    // Must-not-fire: a column that is not a choice has no option set.
    expect(attributes.sprk_name.optionSet).toBeUndefined();
    expect(attributes.sprk_duedate.optionSet).toBeUndefined();
  });

  it('the due date is a calendar date (Date Only), Added is a user-local instant', () => {
    const attributes = hostGridMetadataFor(EVENT_GRID_ENTITY)!.attributes;
    expect(attributes.sprk_duedate.dateTimeBehavior).toBe('DateOnly');
    expect(attributes.createdon.dateTimeBehavior).toBe('UserLocal');
    expect(hostGridMetadataFor(INVOICE_FILE_GRID_ENTITY)!.attributes.createdOn.dateTimeBehavior).toBe('UserLocal');
  });
});

describe('which entities the host answers', () => {
  it('answers the two list entities and no Dataverse entity', () => {
    expect(hostGridMetadataFor('sprk_event')).toBeDefined();
    expect(hostGridMetadataFor('sprk_storedfile')).toBeDefined();
    for (const dataverse of [
      'sprk_invoice',
      'sprk_document',
      'sprk_matter',
      'sprk_project',
      'sprk_gridconfiguration',
      '',
    ]) {
      expect(hostGridMetadataFor(dataverse), dataverse).toBeUndefined();
    }
    // Inherited object members are not entities.
    expect(hostGridMetadataFor('constructor')).toBeUndefined();
    expect(hostGridMetadataFor('toString')).toBeUndefined();
  });

  it('returns a copy: a consumer that changes it does not change the next answer', () => {
    const first = hostGridMetadataFor(EVENT_GRID_ENTITY)!;
    first.attributes.sprk_name.displayName = 'Changed';
    delete first.attributes.sprk_status;
    const second = hostGridMetadataFor(EVENT_GRID_ENTITY)!;
    expect(second.attributes.sprk_name.displayName).toBe('Event');
    expect(second.attributes.sprk_status).toBeDefined();
  });
});

describe('gridDataverseClient answers the two entities from the host and never from the BFF', () => {
  // With NO active backend every BFF-bound grid call rejects ("No backend is active") before any token or fetch, so a call that
  // resolves here provably did not go to the BFF.
  async function freshClient() {
    vi.resetModules();
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation(async () => {
      throw new Error('no network in this test');
    });
    const mod = await import('../src/services/gridDataverseClient');
    // Importing the auth stack reads the Teams SDK's domain list; only what the client calls AFTER the import counts.
    fetchSpy.mockClear();
    return { gridDataverseClient: mod.gridDataverseClient, fetchSpy };
  }

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('must-fire: retrieveEntityMetadata(sprk_event / sprk_storedfile) is the host definition and makes no BFF call', async () => {
    const { gridDataverseClient, fetchSpy } = await freshClient();

    const events = await gridDataverseClient.retrieveEntityMetadata('sprk_event');
    const files = await gridDataverseClient.retrieveEntityMetadata('sprk_storedfile');

    expect(events).toEqual(hostGridMetadataFor('sprk_event'));
    expect(files).toEqual(hostGridMetadataFor('sprk_storedfile'));
    expect(fetchSpy).not.toHaveBeenCalled();
  });

  it('must-not-fire: a Dataverse entity is still the BFF-bound call (it needs an active backend)', async () => {
    const { gridDataverseClient, fetchSpy } = await freshClient();

    await expect(gridDataverseClient.retrieveEntityMetadata('sprk_invoice')).rejects.toThrow(/No backend is active/);
    await expect(gridDataverseClient.retrieveEntityMetadata('sprk_document')).rejects.toThrow(/No backend is active/);
    expect(fetchSpy).not.toHaveBeenCalled();
  });

  it('the harness serves the committed configuration files (the ids the host names)', () => {
    const onDisk = (name: string) =>
      JSON.parse(readFileSync(path.resolve(__dirname, '../../../../config/' + name), 'utf8')) as { id: string };
    expect(onDisk('external-record-events.gridconfiguration.json').id).toBe(EVENTS_GRID_FILE.id);
    expect(onDisk('external-invoice-files.gridconfiguration.json').id).toBe(FILES_GRID_FILE.id);
  });
});
