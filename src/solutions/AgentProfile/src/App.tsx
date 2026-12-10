/**
 * App: the agent profile page (specialist-legal-agents-contracts-r2 task 031, FR-26). Shows the compiled profile and each layer with its
 * diff against the firm layer, edits the person layer (and the matter layer when the page was opened on a matter and the caller has Write),
 * rolls a layer back to a listed version, and imports a legal-profile.md. Every decision is the BFF's: a refusal is shown from its
 * `errorCode` and leaves the shown state untouched; a conflict offers a reload.
 */

import * as React from 'react';
import { Button, Spinner, Tab, TabList, Text, makeStyles, tokens } from '@fluentui/react-components';
import { ArrowClockwiseRegular } from '@fluentui/react-icons';
import type { ApiFailure, EditableKind, ImportInfo, LayerBody, ProfileApi, ProfileView, WriteResult } from './services/profileApi';
import { CompiledPanel } from './components/CompiledPanel';
import { EditPanel } from './components/EditPanel';
import { ImportPanel } from './components/ImportPanel';
import { LayersPanel } from './components/LayersPanel';
import { RefusalBanner } from './components/RefusalBanner';
import { VersionsPanel } from './components/VersionsPanel';

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    height: '100%',
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
  },
  header: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    paddingTop: tokens.spacingVerticalM,
    paddingBottom: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalL,
    paddingRight: tokens.spacingHorizontalL,
    flexShrink: 0,
  },
  notices: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalL,
    paddingRight: tokens.spacingHorizontalL,
  },
  refresh: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS },
  notice: { outlineStyle: 'none' },
  tabs: { paddingLeft: tokens.spacingHorizontalM, paddingRight: tokens.spacingHorizontalM, flexShrink: 0 },
  body: {
    flex: '1 1 0',
    minHeight: 0,
    overflowY: 'auto',
    padding: tokens.spacingHorizontalL,
  },
  centered: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    gap: tokens.spacingVerticalM,
    flex: '1 1 0',
  },
});

/** The version number a layer is at now: the version in force, or 0 when it has none yet (what the server compares `baseVersion` with). */
const baseVersionOf = (view: ProfileView | null, kind: EditableKind): number =>
  view?.layers.find(l => l.layer === kind)?.versionNumber ?? view?.editable.find(e => e.layer === kind)?.activeVersionNumber ?? 0;

type TabId = 'compiled' | 'layers' | 'edit' | 'versions' | 'import';

export interface AppProps {
  api: ProfileApi;
  /** The matter the page was opened on, if any. */
  matterId?: string;
}

export const App: React.FC<AppProps> = ({ api, matterId }) => {
  const s = useStyles();
  const [view, setView] = React.useState<ProfileView | null>(null);
  const [loading, setLoading] = React.useState(true);
  /** Why the profile could not be read (nothing to show). */
  const [loadFailure, setLoadFailure] = React.useState<ApiFailure | null>(null);
  /** The last refused write, shown above the tabs; the shown profile is not touched by it. */
  const [failure, setFailure] = React.useState<ApiFailure | null>(null);
  const [notice, setNotice] = React.useState<string | null>(null);
  const [busy, setBusy] = React.useState(false);
  const [tab, setTab] = React.useState<TabId>('compiled');
  const [importResult, setImportResult] = React.useState<{ info: ImportInfo; written: boolean } | null>(null);
  const requests = React.useRef(0);
  const noticeRef = React.useRef<HTMLDivElement>(null);

  const load = React.useCallback(async () => {
    const id = ++requests.current;
    setLoading(true);
    setLoadFailure(null);
    const res = await api.get(matterId);
    if (id !== requests.current) return;
    if (res.ok) setView(res.value);
    else setLoadFailure(res.failure);
    setLoading(false);
  }, [api, matterId]);

  React.useEffect(() => {
    void load();
  }, [load]);

  /** Runs one write. On success the profile is read again; on a refusal nothing shown changes. */
  // After a save, rollback or import, focus moves to the result notice, so a keyboard or screen-reader user lands on the outcome.
  React.useEffect(() => {
    if (notice) noticeRef.current?.focus();
  }, [notice]);

  const write = async (run: () => Promise<{ ok: true; value: WriteResult } | { ok: false; failure: ApiFailure }>, done: (r: WriteResult) => string) => {
    setBusy(true);
    setFailure(null);
    setNotice(null);
    const res = await run();
    if (res.ok) {
      setNotice(done(res.value));
      await load();
    } else {
      setFailure(res.failure);
    }
    setBusy(false);
    return res;
  };

  const onSave = (kind: EditableKind, body: LayerBody, baseVersion: number) =>
    write(() => api.put(kind, body, baseVersion, matterId), r => `Saved the ${kind} layer as version ${r.versionNumber}.`);

  const onRollback = (kind: EditableKind, versionId: string, versionNumber: number) =>
    write(
      () => api.rollback(kind, versionId, baseVersionOf(view, kind), matterId),
      r => `Rolled the ${kind} layer back to version ${versionNumber}, saved as version ${r.versionNumber}.`
    );

  const onImport = async (markdown: string, side: string) => {
    setImportResult(null);
    const res = await write(
      () => api.importPerson(markdown, side, baseVersionOf(view, 'person')),
      r => `Imported ${r.import?.positionsRead ?? 0} position(s) into the person layer as version ${r.versionNumber}.`
    );
    if (res.ok) {
      if (res.value.import) setImportResult({ info: res.value.import, written: true });
    } else if (res.failure.importInfo) {
      setImportResult({ info: res.failure.importInfo, written: false });
    }
  };

  const reload = () => {
    setFailure(null);
    setNotice(null);
    void load();
  };

  let body: React.ReactNode;
  if (loading && !view) {
    body = (
      <div className={s.centered}>
        <Spinner label="Loading your profile..." />
      </div>
    );
  } else if (!view) {
    body = (
      <div className={s.body}>
        {loadFailure && <RefusalBanner failure={loadFailure} onReload={reload} onDismiss={() => setLoadFailure(null)} />}
        <Button appearance="primary" onClick={reload}>
          Try again
        </Button>
      </div>
    );
  } else {
    body = (
      <div className={s.body}>
        {tab === 'compiled' && <CompiledPanel compiled={view.compiled} />}
        {tab === 'layers' && <LayersPanel layers={view.layers} />}
        {/* The edit panel stays mounted (hidden) so a draft survives a switch of section. */}
        <div hidden={tab !== 'edit'}>
          <EditPanel view={view} matterId={matterId} busy={busy} onSave={onSave} onKindChange={() => setFailure(null)} />
        </div>
        {tab === 'versions' && <VersionsPanel layers={view.editable} busy={busy} onRollback={onRollback} />}
        {tab === 'import' && <ImportPanel busy={busy} result={importResult} onImport={onImport} />}
      </div>
    );
  }

  return (
    <div className={s.root}>
      <div className={s.header}>
        <div>
          <Text as="h1" size={600} weight="semibold">
            Agent profile
          </Text>
          {matterId && <Text block>Showing the profile as it applies to this matter.</Text>}
        </div>
        <div className={s.refresh}>
          {loading && view && <Spinner size="tiny" label="Refreshing..." labelPosition="after" />}
          <Button appearance="subtle" icon={<ArrowClockwiseRegular />} onClick={reload} disabled={loading || busy} aria-label="Refresh">
            Refresh
          </Button>
        </div>
      </div>
      <div className={s.notices}>
        {failure && <RefusalBanner failure={failure} onReload={reload} onDismiss={() => setFailure(null)} />}
        {view && loadFailure && <RefusalBanner failure={loadFailure} onReload={reload} onDismiss={() => setLoadFailure(null)} alwaysReload />}
        {/* One live region, always mounted, for the outcome of a save, rollback or import. */}
        <div role="status" aria-live="polite" tabIndex={-1} ref={noticeRef} data-testid="notice" className={s.notice}>
          {notice && <Text>{notice}</Text>}
        </div>
      </div>
      {view && (
        <div className={s.tabs}>
          <TabList selectedValue={tab} onTabSelect={(_, d) => setTab(d.value as TabId)} aria-label="Profile sections">
            <Tab value="compiled">Compiled profile</Tab>
            <Tab value="layers">Layers</Tab>
            <Tab value="edit">Edit</Tab>
            <Tab value="versions">Versions</Tab>
            <Tab value="import">Import</Tab>
          </TabList>
        </div>
      )}
      {body}
    </div>
  );
};
