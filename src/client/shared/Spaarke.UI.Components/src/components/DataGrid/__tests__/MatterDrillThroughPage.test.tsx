/**
 * MatterDrillThroughPage.test -- the shared body of the matter-scoped drill-through Custom Pages (#3052), formerly copied into
 * `sprk_invoicespage` and `sprk_kpiassessmentspage`.
 *
 * Must-fire: the Matter id resolves from each launch shape (direct `?matterId=`, VisualHost's form-encoded `data` envelope, a legacy JSON
 * envelope, the hosting form) and reaches the shell as `parentContext`; the page's own `configId` reaches the shell; "back" closes the window.
 * Must-not-fire: with no Matter id anywhere the shell gets NO `parentContext` (an unscoped grid), and the log line carries the page's label.
 * The shell is a stand-in: only what the page hands it is under test.
 */
import * as React from 'react';
import { render } from '@testing-library/react';
import { MatterDrillThroughPage, parseMatterId } from '../MatterDrillThroughPage';

const mockShell = jest.fn();
jest.mock('../DataGridPageShell', () => ({
  DataGridPageShell: (props: unknown) => {
    mockShell(props);
    return <div data-testid="shell-stub" />;
  },
}));

const mockHostFormRecordId = jest.fn<string | undefined, []>();
jest.mock('../../../utils/xrmContext', () => ({
  getHostFormRecordId: () => mockHostFormRecordId(),
}));

const MATTER = 'a1b2c3d4-0000-4000-8000-000000000001';

function launchWith(search: string): void {
  window.history.replaceState({}, '', `/page.html${search}`);
}

let info: jest.SpyInstance;
beforeEach(() => {
  jest.clearAllMocks();
  mockHostFormRecordId.mockReturnValue(undefined);
  info = jest.spyOn(console, 'info').mockImplementation(() => undefined);
  launchWith('');
});
afterEach(() => {
  jest.restoreAllMocks();
});

describe('parseMatterId', () => {
  it('reads a direct-launch ?matterId=', () => {
    launchWith(`?matterId=${MATTER}`);
    expect(parseMatterId('p')).toBe(MATTER);
  });

  it("reads VisualHost's form-encoded data envelope (filterValue)", () => {
    launchWith(`?data=${encodeURIComponent(`entityName=sprk_invoice&filterValue=${MATTER}&mode=drill`)}`);
    expect(parseMatterId('p')).toBe(MATTER);
  });

  it('reads a legacy JSON envelope', () => {
    launchWith(`?data=${encodeURIComponent(JSON.stringify({ matterId: MATTER }))}`);
    expect(parseMatterId('p')).toBe(MATTER);
  });

  it("falls back to the hosting form's record id", () => {
    mockHostFormRecordId.mockReturnValue(`{${MATTER.toUpperCase()}}`);
    expect(parseMatterId('p')).toBe(MATTER);
  });

  it('returns an empty id, without throwing, when nothing resolves (malformed envelope included)', () => {
    launchWith('?data=%7Bnot-json');
    expect(parseMatterId('p')).toBe('');
  });

  it("logs under the page's own label", () => {
    launchWith(`?matterId=${MATTER}`);
    parseMatterId('sprk_kpiassessmentspage');
    expect(info).toHaveBeenCalledWith('[sprk_kpiassessmentspage] parseMatterId resolved to:', MATTER);
  });
});

describe('MatterDrillThroughPage', () => {
  it('hands the shell its config id and the Matter as parentContext (also under the configjson key)', () => {
    launchWith(`?matterId=${MATTER}`);
    render(<MatterDrillThroughPage configId="cfg-1" logLabel="sprk_invoicespage" />);

    const props = mockShell.mock.calls[0][0];
    expect(props.configId).toBe('cfg-1');
    expect(props.parentContext).toEqual({ entityType: 'sprk_matter', id: MATTER, name: '', matterId: MATTER });
  });

  it('gives the shell no parentContext when no Matter id resolves', () => {
    render(<MatterDrillThroughPage configId="cfg-2" logLabel="sprk_invoicespage" />);

    expect(mockShell.mock.calls[0][0].parentContext).toBeUndefined();
  });

  it('closes the window on back', () => {
    const close = jest.spyOn(window, 'close').mockImplementation(() => undefined);
    render(<MatterDrillThroughPage configId="cfg-3" logLabel="sprk_invoicespage" />);

    mockShell.mock.calls[0][0].onBack();
    expect(close).toHaveBeenCalledTimes(1);
  });
});
