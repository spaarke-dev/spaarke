/**
 * Wiring the view logic cannot show (review of task 196, findings 1, 3 and 4). The suites run in a node environment without a renderer
 * (jest.config.cjs), so these read the components' source with comments removed and check the wiring the decisions rely on:
 *
 * - finding 1: no view promotes access to `admin` (a successful read is not a billing-admin signal), and New Procedure uses
 *   `canCreateProcedure`;
 * - finding 3: every form dialog passes `onRetry` to its NoticeBar, and the detail view passes one to every form dialog;
 * - finding 4: the detail view's reload starts a poll for each version `versionsToWatch` returns.
 *
 * Must-fire controls run each check on fixed text.
 */

import * as fs from 'fs';
import * as path from 'path';

const SRC = path.resolve(__dirname, '..');
const read = (rel: string): string =>
  fs.readFileSync(path.join(SRC, rel), 'utf8').replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:'"`])\/\/.*$/gm, '$1');

/** Every `<Tag ...>` opening element of `tag` in `code`, as text. */
const elements = (code: string, tag: string): string[] => code.match(new RegExp(`<${tag}\\b[^>]*?/?>`, 'gs')) ?? [];
const promotesToAdmin = (code: string): boolean => /setAccess\([^;]*'admin'/.test(code);
const missingRetry = (els: string[]): string[] => els.filter(e => !/\bonRetry=/.test(e));

describe('review finding 1: writes need a positive signal', () => {
  it('no view sets access to admin, and New Procedure uses canCreateProcedure', () => {
    for (const f of ['App.tsx', 'components/ProcedureDetailView.tsx', 'components/ProcedureListView.tsx']) expect(promotesToAdmin(read(f))).toBe(false);
    expect(read('App.tsx')).toMatch(/canCreate=\{canCreateProcedure\(access, canCreate\)\}/);
  });

  it('must-fire control', () => {
    expect(promotesToAdmin("const loaded = () => setAccess(prev => (prev === 'readOnly' ? prev : 'admin'));")).toBe(true);
  });
});

describe('review finding 3: the form dialogs show Retry', () => {
  it('every NoticeBar in a form dialog gets onRetry', () => {
    const bars = [...elements(read('components/ProcedureFormModal.tsx'), 'NoticeBar'), ...elements(read('components/VersionModals.tsx'), 'NoticeBar')];
    expect(bars.length).toBe(4);
    expect(missingRetry(bars)).toEqual([]);
  });

  it('the detail view passes onRetry to every form dialog', () => {
    const code = read('components/ProcedureDetailView.tsx');
    const dialogs = ['ProcedureFormModal', 'VersionDatesModal', 'UploadModal', 'PublishModal'].flatMap(t => elements(code, t));
    expect(dialogs.length).toBe(4);
    expect(missingRetry(dialogs)).toEqual([]);
  });

  it('must-fire control', () => {
    expect(missingRetry(elements('<NoticeBar notice={notice} hideFieldErrors />', 'NoticeBar'))).toHaveLength(1);
  });
});

describe('review finding 4: a reload watches pending runs', () => {
  it('reload starts a poll for each version versionsToWatch returns', () => {
    expect(read('components/ProcedureDetailView.tsx')).toMatch(/for \(const versionId of versionsToWatch\([^)]*\)\)\s*\{\s*watchRef\.current\(versionId/);
  });
});
