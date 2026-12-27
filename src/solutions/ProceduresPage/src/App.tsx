/**
 * Procedures page shell (ebilling-r1 task 196): the Procedure list and one Procedure with its versions. No router (ADR-026): the open
 * Procedure is state.
 *
 * Access is decided by the server, never guessed (design note section 4). The page starts `unknown`; a successful `GET /procedures/{id}`
 * makes it `admin`, and any 403 on a write turns it `readOnly` (the "Billing administrators only" notice, every write button hidden).
 * A 503 `ebilling.disabled` shows the feature-disabled notice. The list is the `Xrm.WebApi` read (A1); it shows only what that read returns.
 */

import * as React from 'react';
import { makeStyles, tokens } from '@fluentui/react-components';
import type { ILookupItem } from '@spaarke/ui-components';
import { NoticeBar, PageNotice } from './components/Notices';
import { ProcedureDetailView } from './components/ProcedureDetailView';
import { ProcedureFormModal } from './components/ProcedureFormModal';
import { ProcedureListView } from './components/ProcedureListView';
import type { FileActionDeps } from './services/fileActions';
import type { Lookups } from './services/lookups';
import { isEbillingDisabled, type FieldError, type ProcedureApi } from './services/procedureApi';
import {
  BILLING_ADMIN_ONLY_TEXT,
  BILLING_ADMIN_ONLY_TITLE,
  afterWriteFailure,
  canCreateProcedure,
  readCanCreate,
  type Notice,
  type PageAccess,
} from './services/procedureActions';
import { buildCreateRequest, EMPTY_PROCEDURE_FORM, type ProcedureFormValues } from './services/procedureForm';
import { createLatestGuard } from './services/latestGuard';
import { DEFAULT_FILTERS, loadLatestList, type ProcedureList, type ProcedureListFilters } from './services/procedureList';
import type { IDataService } from '@spaarke/ui-components';

const useStyles = makeStyles({
  root: {
    display: 'flex', flexDirection: 'column', height: '100%', overflow: 'hidden',
    backgroundColor: tokens.colorNeutralBackground1, color: tokens.colorNeutralForeground1,
  },
  banner: { padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalL} 0` },
  fill: { flexGrow: 1, minHeight: 0 },
});

export interface AppProps {
  api: ProcedureApi;
  lookups: Lookups;
  /** The read-only data service the list reads through (`Xrm.WebApi`). */
  listData: Pick<IDataService, 'retrieveMultipleRecords'>;
  fileDeps: FileActionDeps;
  openRuleReview: (ruleSetId: string) => Promise<boolean>;
  /** A Procedure to open at launch (a hint only: `GET /procedures/{id}` decides). */
  initialProcedureId?: string;
}

export const App: React.FC<AppProps> = ({ api, lookups, listData, fileDeps, openRuleReview, initialProcedureId }) => {
  const s = useStyles();
  const [access, setAccess] = React.useState<PageAccess>('byFlags');
  // GET /procedures/permissions, read once on the first list load; false until it answers true (UX only: POST /procedures decides).
  const [canCreate, setCanCreate] = React.useState(false);
  const canCreateAsked = React.useRef(false);
  const [disabled, setDisabled] = React.useState(false);
  const [openId, setOpenId] = React.useState<string | null>(initialProcedureId ?? null);
  const [openNotice, setOpenNotice] = React.useState<Notice | null>(null);
  const [filters, setFilters] = React.useState<ProcedureListFilters>(DEFAULT_FILTERS);
  const [firm, setFirm] = React.useState<ILookupItem | null>(null);
  const [list, setList] = React.useState<ProcedureList | null>(null);
  const [listNotice, setListNotice] = React.useState<Notice | null>(null);
  const [creating, setCreating] = React.useState(false);
  const [createBusy, setCreateBusy] = React.useState(false);
  const [createErrors, setCreateErrors] = React.useState<FieldError[]>([]);
  const [createNotice, setCreateNotice] = React.useState<Notice | null>(null);

  // One ticket per list load: a load whose filters were changed before it answered is dropped (loadLatestList).
  const listGuard = React.useRef(createLatestGuard());
  const loadList = React.useCallback(async (f: ProcedureListFilters): Promise<void> => {
    await loadLatestList(listGuard.current, listData, f, {
      begin: () => setList(null),
      loaded: value => {
        setList(value);
        setListNotice(null);
      },
      failed: message => {
        setList({ rows: [], truncated: false });
        setListNotice({ intent: 'error', title: 'The Procedures could not be loaded', lines: [message], retry: true });
      },
    });
  }, [listData]);

  React.useEffect(() => {
    if (!openId) void loadList(filters);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [openId, filters]);

  React.useEffect(() => {
    if (openId || canCreateAsked.current) return;
    canCreateAsked.current = true;
    void readCanCreate(api).then(answer => {
      canCreateAsked.current = answer !== null; // no answer: ask again the next time the list is shown
      setCanCreate(answer === true);
    });
  }, [openId, api]);

  const readOnly = React.useCallback(() => setAccess('readOnly'), []);
  const disable = React.useCallback(() => setDisabled(true), []);

  const create = async (values: ProcedureFormValues) => {
    setCreateBusy(true);
    const result = await api.create(buildCreateRequest(values));
    setCreateBusy(false);
    if (result.ok) {
      setCreating(false);
      setCreateErrors([]);
      setCreateNotice(null);
      setOpenNotice({ intent: 'success', title: 'Procedure created', lines: ['Add its first version, then upload the document.'] });
      setOpenId(result.value.id.toLowerCase());
      return;
    }
    const decision = afterWriteFailure('create', result.failure);
    if (decision.disabled || isEbillingDisabled(result.failure)) {
      setCreating(false);
      setDisabled(true);
      return;
    }
    if (decision.readOnly) {
      setCreating(false);
      setAccess('readOnly');
      setListNotice(decision.notice);
      return;
    }
    if (!decision.keepDialog) {
      // An unknown outcome (no response, a 5xx): close the dialog, refresh the list and say to check it before creating again; no Retry.
      setCreating(false);
      setCreateErrors([]);
      setCreateNotice(null);
      // The refresh clears the list notice when it succeeds, so the notice is set after it.
      if (decision.reload) await loadList(filters);
      setListNotice(decision.notice);
      return;
    }
    setCreateErrors(decision.fieldErrors);
    setCreateNotice(decision.notice);
  };

  if (disabled) {
    return (
      <PageNotice testId="ebilling-disabled" title="eBilling is not enabled">
        The eBilling feature is switched off for this environment, so Procedures cannot be managed here. Ask an administrator to enable it.
      </PageNotice>
    );
  }

  return (
    <div className={s.root}>
      {access === 'readOnly' && (
        <div className={s.banner} data-testid="read-only-banner">
          <NoticeBar notice={{ intent: 'warning', title: BILLING_ADMIN_ONLY_TITLE, lines: [BILLING_ADMIN_ONLY_TEXT] }} />
        </div>
      )}

      <div className={s.fill}>
        {openId ? (
          <ProcedureDetailView
            key={openId}
            api={api}
            lookups={lookups}
            fileDeps={fileDeps}
            procedureId={openId}
            access={access}
            onReadOnly={readOnly}
            onDisabled={disable}
            onBack={() => {
              setOpenId(null);
              setOpenNotice(null);
            }}
            openRuleReview={openRuleReview}
            initialNotice={openNotice}
          />
        ) : (
          <ProcedureListView
            list={list}
            notice={listNotice}
            filters={filters}
            firm={firm}
            lookups={lookups}
            canCreate={canCreateProcedure(access, canCreate)}
            onFilters={(f, item) => {
              setFirm(item);
              setFilters(f);
            }}
            onOpen={id => setOpenId(id)}
            onRefresh={() => void loadList(filters)}
            onCreate={() => {
              setCreateErrors([]);
              setCreateNotice(null);
              setCreating(true);
            }}
            onDismissNotice={() => setListNotice(null)}
          />
        )}
      </div>

      <ProcedureFormModal
        open={creating}
        mode="create"
        initial={EMPTY_PROCEDURE_FORM}
        initialNames={{}}
        lookups={lookups}
        busy={createBusy}
        fieldErrors={createErrors}
        notice={createNotice}
        onClose={() => setCreating(false)}
        onSubmit={v => void create(v)}
      />
    </div>
  );
};
