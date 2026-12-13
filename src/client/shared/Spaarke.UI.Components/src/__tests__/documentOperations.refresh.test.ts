/**
 * `sprk_DocumentOperations.js` 1.28.4: the Document form's Refresh button never saves unsaved edits (command-bar decision 14).
 *
 * The platform Refresh is hidden on the Document form, so Spaarke's Refresh is the only one. It used refreshForm, which
 * calls `formContext.data.refresh(true)` and so SAVED a dirty record: a user refreshing to throw an edit away kept it.
 * Now a dirty form asks "Discard and refresh" / "Cancel"; the refresh itself is `refresh(false)`.
 *
 * Runs the REAL script injected into the jsdom window, as documentOperations.deleteConflict.test.ts does.
 */
import * as fs from 'fs';
import * as path from 'path';
import { declaredScriptVersion } from './helpers/scriptVersion';

const CLIENT_ROOT = path.resolve(__dirname, '../../../..');
const SCRIPT = path.join(CLIENT_ROOT, 'webresources/js/sprk_DocumentOperations.js');

const DOCUMENT_ID = 'aaaaaaaa-1111-2222-3333-444444444444';

// eslint-disable-next-line @typescript-eslint/no-explicit-any
type Win = typeof window & { Spaarke?: any; Xrm?: any };
const win = window as Win;

function load() {
  // The script's top-level `var Spaarke` makes the global non-configurable (cannot be deleted): reset it instead.
  win.Spaarke = {};
  const script = document.createElement('script');
  script.textContent = fs.readFileSync(SCRIPT, 'utf8');
  document.head.appendChild(script);
  expect(win.Spaarke.Document.Config.version).toBe(declaredScriptVersion(SCRIPT)); // the real script ran
  return win.Spaarke.Document;
}

function formContext(dirty: boolean, refresh: () => Promise<void> = () => Promise.resolve()) {
  return {
    data: {
      entity: { getId: () => `{${DOCUMENT_ID.toUpperCase()}}` },
      getIsDirty: jest.fn(() => dirty),
      refresh: jest.fn(refresh),
    },
    ui: { refreshRibbon: jest.fn() },
    getAttribute: (name: string) => (name === 'sprk_documentname' ? { getValue: () => 'brief.docx' } : null),
  };
}

function xrm(confirmed: boolean) {
  return {
    Navigation: {
      openConfirmDialog: jest.fn().mockResolvedValue({ confirmed }),
      navigateTo: jest.fn(),
    },
  };
}

describe('sprk_DocumentOperations.js refreshDocument: the Document form Refresh never saves unsaved edits', () => {
  beforeEach(() => {
    jest.spyOn(console, 'log').mockImplementation(() => undefined);
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    jest.spyOn(console, 'error').mockImplementation(() => undefined);
  });

  afterEach(() => {
    jest.restoreAllMocks();
    delete win.Xrm;
  });

  it('a clean form: refreshes without saving and without asking', async () => {
    const ops = load();
    win.Xrm = xrm(true);
    const form = formContext(false);

    await ops.refreshDocument(form);

    expect(win.Xrm.Navigation.openConfirmDialog).not.toHaveBeenCalled();
    expect(form.data.refresh).toHaveBeenCalledWith(false);
    expect(form.ui.refreshRibbon).toHaveBeenCalledTimes(1);
  });

  it('a dirty form, "Discard and refresh": refreshes without saving', async () => {
    const ops = load();
    win.Xrm = xrm(true);
    const form = formContext(true);

    await ops.refreshDocument(form);

    expect(win.Xrm.Navigation.openConfirmDialog.mock.calls[0][0]).toMatchObject({
      confirmButtonLabel: 'Discard and refresh',
      cancelButtonLabel: 'Cancel',
    });
    expect(form.data.refresh).toHaveBeenCalledTimes(1);
    expect(form.data.refresh).toHaveBeenCalledWith(false);
  });

  it('a dirty form, Cancel: nothing is refreshed or saved', async () => {
    const ops = load();
    win.Xrm = xrm(false);
    const form = formContext(true);

    await ops.refreshDocument(form);

    expect(form.data.refresh).not.toHaveBeenCalled();
    expect(form.ui.refreshRibbon).not.toHaveBeenCalled();
  });

  it('a failed refresh: reopens the record instead of leaving a stale form', async () => {
    const ops = load();
    win.Xrm = xrm(true);
    const form = formContext(false, () => Promise.reject(new Error('refresh failed')));

    await ops.refreshDocument(form);

    expect(win.Xrm.Navigation.navigateTo).toHaveBeenCalledWith(
      expect.objectContaining({ pageType: 'entityrecord', entityName: 'sprk_document' })
    );
  });
});
