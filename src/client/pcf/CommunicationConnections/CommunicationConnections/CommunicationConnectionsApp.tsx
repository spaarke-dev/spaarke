/**
 * CommunicationConnectionsApp — the React root for the multi-association review PCF.
 *
 * Reads the task-015 provenance + status from the control context, renders the
 * ported `ConnectionsEditor` (rail layout — the OOB form's 34% accessories
 * column), and wires the review affordances to the REAL write path:
 *   - Confirm / Accept-all / File-here → `applyRegardingSelection` (shared
 *     `applyResolverFields`, ADR-024) then advance `sprk_associationstatus` to
 *     Resolved once every review slot is confirmed.
 *   - Change → capture an override reason (feedback signal persisted into the
 *     provenance JSON; NO learning loop).
 *   - Link another → OOB `Xrm.Utility.lookupObjects` across the regarding catalog
 *     → `applyRegardingSelection`.
 *   - Create from this email → launch the target create form (Event / To Do /
 *     Invoice) via `Xrm.Navigation`. Full create-and-link defers to W5.
 *
 * No self-bootstrapped auth: the PCF reads/writes via the host `context.webAPI`
 * (ADR-022 / ADR-028). No new regarding mechanism (§11) — every write delegates
 * to the shared service through `ConnectionsWriteHandler`.
 */

import * as React from 'react';
import {
  makeStyles,
  tokens,
  Text,
  Link,
  MessageBar,
  MessageBarBody,
  Dialog,
  DialogSurface,
  DialogBody,
  DialogTitle,
  DialogContent,
  DialogActions,
  Textarea,
  Button,
  Toolbar,
  ToolbarButton,
  Tooltip,
} from '@fluentui/react-components';
import { regardingRowStyles } from '@spaarke/ui-components/dist/theme/regardingRowStyles';
import { ArrowClockwiseRegular, Dismiss24Regular, Search20Regular } from '@fluentui/react-icons';
import {
  TODO_REGARDING_CATALOG,
  cleanGuid,
  readSameOriginRecordTarget,
  resolveRegardingPairTable,
  type IRetrieveRecordWebApi,
  resolveRegardingRecordTarget,
  type IPolymorphicWebApi,
  OOB_MODAL_SIZES,
  getXrm,
} from '@spaarke/ui-components';
import { IInputs } from './generated/ManifestTypes';
import { AssociationStatus, type ICommunicationRecord } from './types';
import {
  parseProvenance,
  deriveConnections,
  mergeFiledConnections,
  groupConnectionsByAction,
  COMMUNICATION_REGARDING_FIELDS,
  candidateDisplayKey,
  entityLabel,
  looksLikeGuid,
  resolveCandidateDisplayValues,
  type CandidateDisplayLookup,
  type CandidateDisplayValue,
  type Connection,
  applyRegardingSelection,
  advanceAssociationStatus,
  leftBehindNotice,
  STILL_FILING_WARNING,
  persistOverrideReason,
  unlinkRegarding,
  type IResolverWriteContext,
  type IRegardingSelection,
} from '@spaarke/communication-components/logic/connections';
import { ConnectionsEditor } from './ConnectionsEditor';
import { refileThroughBff, associationStatusThroughBff } from './bffWrites';
import { resolveTitle } from './title';

const useStyles = makeStyles({
  root: { height: '100%', width: '100%', display: 'flex', flexDirection: 'column' },
  errorWrap: { padding: tokens.spacingHorizontalM },
  footer: {
    marginTop: 'auto',
    paddingTop: tokens.spacingVerticalS,
    paddingInline: tokens.spacingHorizontalL,
    display: 'flex',
    justifyContent: 'flex-end',
  },
  versionText: { fontSize: tokens.fontSizeBase100, color: tokens.colorNeutralForeground3 },
  dialogHint: { color: tokens.colorNeutralForeground3, paddingBottom: tokens.spacingVerticalS },

  // ── Collapsed on-form card — RegardingResolver "RELATED RECORD" parity (task 131 / UAT R5) ──
  //
  // This card is styled to be visually + behaviorally indistinguishable from the
  // RegardingResolver PCF card that sits next to it on the sprk_communication form.
  // Row 1 = OOB-styled uppercase title (non-clickable) + refresh + lookup; Row 2 =
  // 1fr:2fr Regarding Number (Link) / Regarding Name (Text) grid with OOB field labels.
  //
  // OOB-parity typography: the `title` style copies the Segoe/px values from
  // RegardingResolverApp so both cards match the Dataverse OOB section header;
  // `fieldLabel` / `recordName` come from the shared regardingRowStyles. Colours are
  // Fluent tokens so they follow the theme in light and dark (ADR-021).
  card: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
    // RegardingResolver parity: paddingTop 0 so the OOB-styled title aligns with the
    // adjacent OOB section headers; right/bottom/left preserved at spacingHorizontalS.
    paddingTop: 0,
    paddingRight: tokens.spacingHorizontalS,
    paddingBottom: tokens.spacingHorizontalS,
    paddingLeft: tokens.spacingHorizontalS,
  },
  row1: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    minHeight: '32px',
  },
  // Row-1 title — Dataverse OOB section-header parity (copied verbatim from
  // RegardingResolverApp `title`: Segoe UI 14px / weight 600 / primary text colour token /
  // padding '2px 0px 4px' / uppercase / letterSpacing 0). This row is NOT clickable (task 131 reverts the W11 B11-4 header-opens-modal).
  title: {
    fontFamily:
      '"Segoe UI", "Segoe UI Web (West European)", -apple-system, BlinkMacSystemFont, Roboto, "Helvetica Neue", sans-serif',
    fontSize: '14px',
    fontWeight: 600,
    color: tokens.colorNeutralForeground1,
    padding: '2px 0px 4px',
    letterSpacing: 0,
    textTransform: 'uppercase',
  },
  // Row-1 actions area — refresh (left) + lookup (right).
  row1Actions: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalXXS,
  },
  refreshToolbar: {
    paddingLeft: 0,
    paddingRight: 0,
    minHeight: 'auto',
  },
  // Flip the lookup magnifier horizontally so it matches the OOB Dataverse lookup
  // icon direction (RegardingResolver applies the same scaleX(-1) to its picker svg).
  lookupIcon: {
    transform: 'scaleX(-1)',
  },
  // Modal DialogTitle still uses the token-based section-header (ADR-021). The card
  // title above uses the OOB-parity `title` style; this stays for the modal only.
  sectionHeader: {
    fontSize: tokens.fontSizeBase300,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
    lineHeight: tokens.lineHeightBase300,
    minHeight: '20px',
    paddingTop: tokens.spacingVerticalNone,
    paddingBottom: tokens.spacingVerticalM,
  },
  // Row-2 — 1fr:2fr grid (RegardingResolver parity). Number cell left (1/3),
  // Name cell right (2/3). Empty cells hide entirely (no em-dash).
  // Row-2 grid + OOB-parity label/value text: shared with the sibling control (#2967).
  row2: { ...regardingRowStyles.row2 },
  numberCell: { ...regardingRowStyles.numberCell },
  nameCell: { ...regardingRowStyles.nameCell },
  fieldLabel: { ...regardingRowStyles.fieldLabel },
  recordNumber: { ...regardingRowStyles.recordNumber },
  recordName: { ...regardingRowStyles.recordName },
  // Wizard-standard modal footprint (~80vw × 80vh) so the review grid has room.
  // Flex column so the DialogBody fills the full surface height (B11-6) — the
  // content region grows and the footer pins to the bottom (no empty gap below).
  modalSurface: {
    width: '80vw',
    maxWidth: '1200px',
    height: '80vh',
    maxHeight: '80vh',
    display: 'flex',
    flexDirection: 'column',
  },
  // DialogBody stretches to fill the surface; it keeps its own auto/1fr/auto grid
  // (title / content / actions) so the content row grows and actions pin bottom.
  modalBody: { flexGrow: 1, minHeight: 0 },
  // Content row fills the 1fr track; inner ConnectionsEditor rail owns the scroll
  // (overflow hidden here avoids a double scrollbar).
  modalContent: { minHeight: 0, overflowY: 'hidden', display: 'flex', flexDirection: 'column' },
  // Pinned bottom footer bar holding the Save action (B11-8), right-aligned.
  modalFooter: {
    justifyContent: 'flex-end',
    borderTopWidth: tokens.strokeWidthThin,
    borderTopStyle: 'solid',
    borderTopColor: tokens.colorNeutralStroke2,
    paddingTop: tokens.spacingVerticalM,
  },
});

/** A regarding lookup that is actually populated on the communication (a filed association). */
export interface IFiledAssociation {
  entityType: string;
  recordId: string;
  recordName: string;
}

/** Resolve the host communication record GUID from Xrm.Page. */
function getHostRecordId(): string | undefined {
  // Shared cross-frame walker (task 081 / C-8).
  // `any` view: typed XrmContext does not declare the members used below.
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const xrm = getXrm('page') as any;
  try {
    const id = xrm?.Page?.data?.entity?.getId?.();
    if (typeof id === 'string' && id.length > 0) {
      return cleanGuid(id);
    }
  } catch {
    /* ignore */
  }
  return undefined;
}

/** Refresh the host form after a write so bound fields update transparently. */
async function refreshForm(): Promise<void> {
  // Shared cross-frame walker (task 081 / C-8).
  // `any` view: typed XrmContext does not declare the members used below.
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const xrm = getXrm('page') as any;
  try {
    const data = xrm?.Page?.data;
    const refresh = data?.refresh;
    if (typeof refresh === 'function') {
      const r = refresh.call(data, true);
      if (r && typeof r.then === 'function') await r;
    }
  } catch (err) {
    console.warn('[CommunicationConnections] form refresh failed:', err);
  }
}

/**
 * Row-1 refresh-button handler — RegardingResolver `handleRefreshInternal` parity
 * (task 131). Saves the form (commits any dirty buffered attributes) then refreshes
 * from the server (`data.refresh(true)`, parity with the OOB Refresh ribbon command).
 * Falls back to `window.location.reload()` when no MDA refresh API is available
 * (test harness / canvas app). Defensive throughout — never throws to the host form.
 */
async function handleRefreshInternal(): Promise<void> {
  // Shared cross-frame walker (task 081 / C-8).
  // `any` view: typed XrmContext does not declare the members used below.
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const xrm = getXrm('page') as any;
  try {
    const data = xrm?.Page?.data;
    const save = data?.entity?.save;
    if (typeof save === 'function') {
      const saveResult = save.call(data.entity);
      if (saveResult && typeof saveResult.then === 'function') await saveResult;
    }
    const refresh = data?.refresh;
    if (typeof refresh === 'function') {
      const refreshResult = refresh.call(data, true);
      if (refreshResult && typeof refreshResult.then === 'function') await refreshResult;
      return;
    }
    if (typeof window !== 'undefined' && typeof window.location?.reload === 'function') {
      window.location.reload();
    }
  } catch (err) {
    console.warn('[CommunicationConnections] Refresh failed:', err);
  }
}

/**
 * Resolve the entity + id the Row-2 record-number Link should open (the primary regarding record) when nothing is
 * filed yet, from the denormalized columns of the row:
 *   1. the stored `sprk_regardingrecordurl` when it is a same-origin record URL (relative, or absolute on the current
 *      origin) that names the row's regarding pair (`sprk_regardingrecordid`) or when no pair is known;
 *   2. otherwise the row's PAIR: the record id plus the table of its record type (one `sprk_recordtype_ref` read).
 * There is no name-based guess: once anything is filed the click uses the primary filed association instead, and a
 * name match could pick a different record that shares the name.
 * Returns null when no target can be resolved (the click then does not navigate). Never throws.
 */
async function resolvePrimaryOpenTarget(
  denorm: IPrimaryDenorm,
  webApi: IRetrieveRecordWebApi
): Promise<{ entityName: string; entityId: string } | null> {
  const pairId = cleanGuid(denorm.pairId);
  const fromUrl = readSameOriginRecordTarget(denorm.url);
  if (fromUrl && (!pairId || fromUrl.entityId === pairId)) return fromUrl;
  const pairTable = pairId ? await resolveRegardingPairTable(webApi, denorm.pairTypeId) : null;
  return resolveRegardingRecordTarget(denorm.url, pairTable, pairId);
}

/** The denormalized regarding columns of the host row the number link reads. */
interface IPrimaryDenorm {
  number: string | null;
  name: string | null;
  url: string | null;
  /** `sprk_regardingrecordid` (the pair's record id) */
  pairId: string | null;
  /** `_sprk_regardingrecordtype_value` (the pair's record type row) */
  pairTypeId: string | null;
}

export interface ICommunicationConnectionsAppProps {
  context: ComponentFramework.Context<IInputs>;
  readOnly: boolean;
  version: string;
}

export const CommunicationConnectionsApp: React.FC<ICommunicationConnectionsAppProps> = ({
  context,
  readOnly,
  version,
}) => {
  const s = useStyles();

  const hostEntity = (context.parameters.entity?.raw ?? 'sprk_communication').trim() || 'sprk_communication';
  const provenanceRaw = context.parameters.associationProvenance?.raw ?? null;
  const statusRaw = context.parameters.associationStatus?.raw;
  const status = typeof statusRaw === 'number' ? statusRaw : statusRaw != null ? Number(statusRaw) : null;

  const showVersionFooterRaw = context.parameters.showVersionFooter?.raw;
  const showVersionFooter = showVersionFooterRaw !== false;

  // Configurable section/modal title (default "RELATED RECORDS"), B11-2.
  const title = resolveTitle(context.parameters.titleText?.raw);

  const provenance = React.useMemo(() => parseProvenance(provenanceRaw), [provenanceRaw]);

  // Host record GUID is stable for the lifetime of a review surface (the record
  // always exists) — capture once (S5).
  const hostRecordId = React.useMemo(() => getHostRecordId(), []);

  const record = React.useMemo<ICommunicationRecord>(
    () => ({
      sprk_communicationid: hostRecordId ?? '',
      sprk_associationstatus: status,
      sprk_associationprovenance: provenanceRaw,
    }),
    [hostRecordId, status, provenanceRaw]
  );

  const writeCtx = React.useMemo<IResolverWriteContext>(
    () => ({
      webApi: context.webAPI as unknown as IResolverWriteContext['webApi'],
      hostEntity,
      hostRecordId,
      // v1.7.0 (UAC-r2 task 147 r1, owner round 28 item 1): a regarding write moves the communication into or out of a
      // record, so its owner follows — it is re-filed through the BFF, never written through context.webAPI.
      refileThroughBff,
      // v1.8.0 (task 158 part 3c, owner ruling 2): the association status is changed through the same BFF route, alone.
      associationStatusThroughBff,
    }),
    [context.webAPI, hostEntity, hostRecordId]
  );

  // ── Collapsed card + authoritative filed list ──────────────────────────────
  // The collapsed card shows the PRIMARY FILED association (number + name — see the
  // `primaryFiled` derivation below; task 132 / UAT R5). The denormalized primary
  // (number/name/url) is still read here as the fallback source when nothing is
  // filed yet (outbound draft). The modal lists EVERY filed association by reading
  // each populated typed `sprk_regarding*` lookup — so records added via "Link
  // another" (never in the engine's provenance) still appear. Re-read on a
  // `reloadKey` bump after each successful write.
  const [modalOpen, setModalOpen] = React.useState(false);
  const [reloadKey, setReloadKey] = React.useState(0);
  const [primaryDenorm, setPrimaryDenorm] = React.useState<IPrimaryDenorm>({
    number: null,
    name: null,
    url: null,
    pairId: null,
    pairTypeId: null,
  });
  const [filedAssociations, setFiledAssociations] = React.useState<IFiledAssociation[]>([]);

  React.useEffect(() => {
    if (!hostRecordId) return;
    let cancelled = false;
    void (async () => {
      try {
        // Retrieve WITHOUT $select — the sprk_communication regarding lookups vary by
        // deployment and an unknown field name makes the whole $select throw (which is what
        // made the collapsed card fall back to "not filed" even when a primary was set).
        const rec = await context.webAPI.retrieveRecord('sprk_communication', hostRecordId);
        if (cancelled) return;
        setPrimaryDenorm({
          number: (rec['sprk_regardingrecordnumber'] as string) ?? null,
          name: (rec['sprk_regardingrecordname'] as string) ?? null,
          // Captured for the Row-2 number Link open-target (task 131). Written by the
          // same synchronous outbound enrichment as number/name — the denorm fields are
          // the reliable source (provenance is a no-op for outbound).
          url: (rec['sprk_regardingrecordurl'] as string) ?? null,
          // The pair the URL is derived from (read with the same WITHOUT-$select retrieve).
          pairId: (rec['sprk_regardingrecordid'] as string) ?? null,
          pairTypeId: (rec['_sprk_regardingrecordtype_value'] as string) ?? null,
        });
        // Use the COMMUNICATION regarding field names (sprk_regardingperson for Contact, …),
        // not the sprk_todo TODO_REGARDING_CATALOG names.
        const filed: IFiledAssociation[] = [];
        for (const { field, entityType } of COMMUNICATION_REGARDING_FIELDS) {
          const val = rec[`_${field}_value`];
          if (typeof val === 'string' && val) {
            const nm = rec[`_${field}_value@OData.Community.Display.V1.FormattedValue`];
            filed.push({
              entityType,
              recordId: cleanGuid(val),
              recordName: typeof nm === 'string' && nm ? nm : cleanGuid(val),
            });
          }
        }
        setFiledAssociations(filed);
      } catch (err) {
        console.warn('[CommunicationConnections] filed-association read failed:', err);
      }
    })();
    return () => {
      cancelled = true;
    };
    // Re-read when the bound association data changes too (e.g. the server auto-files
    // after the form is already open), not only on our own writes (reloadKey).
  }, [hostRecordId, context.webAPI, reloadKey, provenanceRaw, status]);

  // Display values for the suggested and filed targets. Candidate names are resolved through the reader's own access;
  // provenance tokens are not a source of display values. The shared resolver reads the catalog-nominated name and
  // number columns through context.webAPI, one read per table; a record the reader cannot read comes back null and its
  // row shows the record type only (no name, no number).
  const [displayValues, setDisplayValues] = React.useState<ReadonlyMap<string, CandidateDisplayValue | null>>(
    new Map()
  );

  React.useEffect(() => {
    const targets = [
      ...(provenance?.candidates ?? []).map(c => ({ entity: c.targetEntity, id: c.targetId })),
      ...filedAssociations.map(f => ({ entity: f.entityType, id: f.recordId })),
    ].filter(t => !!t.entity && !!t.id);
    if (targets.length === 0) return;
    let cancelled = false;
    void resolveCandidateDisplayValues(context.webAPI as unknown as IPolymorphicWebApi, targets).then(values => {
      if (!cancelled) setDisplayValues(values);
    });
    return () => {
      cancelled = true;
    };
  }, [provenance, filedAssociations, context.webAPI]);

  /** A target's display values: a value (readable), null (not readable) or undefined (not resolved yet). */
  const resolveDisplay = React.useCallback<CandidateDisplayLookup>(
    (entity, id) => displayValues.get(candidateDisplayKey(entity, id)),
    [displayValues]
  );

  /**
   * The selection a confirm writes. The record name is the one the reader can read, or empty: provenance stores ids, not
   * display values, so the connection's `targetName` is the target id and must never be written as the regarding name.
   */
  const selectionFor = React.useCallback(
    (entityType: string, recordId: string): IRegardingSelection => ({
      entityType,
      recordId,
      recordName: resolveDisplay(entityType, recordId)?.name ?? '',
    }),
    [resolveDisplay]
  );

  // Full review slot set (used to decide when to advance status to Resolved).
  const reviewSlots = React.useMemo<Connection[]>(() => {
    if (!provenance) return [];
    return deriveConnections(provenance, status === AssociationStatus.Resolved).filter(c => c.status !== 'confirmed');
  }, [provenance, status]);

  const [confirmedFields, setConfirmedFields] = React.useState<Set<string>>(new Set());
  const [primaryField, setPrimaryField] = React.useState<string | null>(null);
  const [busy, setBusy] = React.useState(false);
  const [error, setError] = React.useState<string | null>(null);
  // Task 158 fix round 1 (finding 3): the Confirm's left-behind count and its "still being filed" warning.
  const [notice, setNotice] = React.useState<string | null>(null);
  const [warning, setWarning] = React.useState<string | null>(null);

  // ── Card source of truth: the PRIMARY FILED ASSOCIATION (task 132 / UAT R5) ──
  // The on-form card sources its Regarding Number + Name from the primary FILED
  // association — the SAME reliable path the modal's "Filed" section uses (the
  // matter's real name + provenance-derived number) — NOT the denormalized
  // sprk_regardingrecord* fields, which the INBOUND association path writes
  // backwards (the record NUMBER lands in the NAME field, number field null).
  // Merge the engine's suggested slots with the record's actually-filed typed
  // lookups, group, and take the ★ primary (the explicitly designated primaryField
  // when confirmed, else the first filed slot in SLOT_META priority order — the
  // exact `effectivePrimary` rule ConnectionsEditor uses). Falls back to the denorm
  // fields when nothing is filed yet, so an outbound draft still shows its regarding.
  const filedConnections = React.useMemo<Connection[]>(() => {
    const merged = mergeFiledConnections(
      provenance ? deriveConnections(provenance, status === AssociationStatus.Resolved) : [],
      filedAssociations
    );
    return groupConnectionsByAction(merged, [], confirmedFields, new Set<string>()).filed;
  }, [provenance, status, filedAssociations, confirmedFields]);

  const primaryFiled = React.useMemo<Connection | null>(() => {
    if (filedConnections.length === 0) return null;
    const eff =
      primaryField && filedConnections.some(c => c.field === primaryField) ? primaryField : filedConnections[0].field;
    return filedConnections.find(c => c.field === eff) ?? null;
  }, [filedConnections, primaryField]);

  // Card Name: the filed association's real record name (resolved friendly name when
  // available, else the lookup's formatted value). Card Number: the filed
  // association's provenance-derived reference number, falling back to the denorm
  // number (correct for outbound). Both fall back to the denorm fields when nothing
  // is filed yet.
  // Names are resolved through the reader's own access: a GUID-looking value (the id fallback of a lookup read without
  // its formatted value, or of a name the reader could not read) is no name. Then the written denormalised name — only
  // when it belongs to this record (the row's pair names it, or names nothing) — else the record type.
  const primaryFiledDisplay = primaryFiled ? resolveDisplay(primaryFiled.entity, primaryFiled.targetId) : undefined;
  const isName = (value: string | null | undefined): value is string =>
    typeof value === 'string' && value.trim().length > 0 && !looksLikeGuid(value);
  const denormNameForPrimary =
    primaryFiled &&
    isName(primaryDenorm.name) &&
    (!primaryDenorm.pairId || cleanGuid(primaryDenorm.pairId) === cleanGuid(primaryFiled.targetId))
      ? primaryDenorm.name
      : undefined;
  const cardName = primaryFiled
    ? ([primaryFiledDisplay?.name, primaryFiled.targetName].find(isName) ??
      denormNameForPrimary ??
      entityLabel(primaryFiled.entity))
    : primaryDenorm.name;
  const cardNumber = primaryFiled
    ? (primaryFiledDisplay?.recordNumber ?? primaryFiled.recordNumber ?? primaryDenorm.number)
    : primaryDenorm.number;

  // Override-reason dialog state.
  const [overrideConn, setOverrideConn] = React.useState<Connection | null>(null);
  const [overrideReason, setOverrideReason] = React.useState('');

  /**
   * Advance status to Resolved when every review slot is now confirmed. Answers whether the slots stand confirmed: false
   * when the BFF refused the status (the error is shown). Task 158 fix round 1 (finding 3): the documents the reviewer
   * could not change are counted, and a 409 `refile_unfinished` (saved, some documents still being filed) is no refusal —
   * the same copy as the review panel.
   */
  const maybeAdvanceStatus = React.useCallback(
    async (nextConfirmed: Set<string>): Promise<boolean> => {
      if (reviewSlots.length === 0) return true;
      const allConfirmed = reviewSlots.every(c => nextConfirmed.has(c.field));
      if (!allConfirmed) return true;
      const res = await advanceAssociationStatus(writeCtx);
      if (!res.success) {
        setError(res.error ?? 'Could not update the association status.');
        return false;
      }
      if (typeof res.documentsLeftBehind === 'number' && res.documentsLeftBehind > 0) {
        setNotice(leftBehindNotice(res.documentsLeftBehind));
      }
      if (res.documentsStillFiling) setWarning(`Confirmed. ${STILL_FILING_WARNING}`);
      return true;
    },
    [reviewSlots, writeCtx]
  );

  const fileSelection = React.useCallback(
    async (field: string, selection: IRegardingSelection): Promise<void> => {
      setBusy(true);
      setError(null);
      setNotice(null);
      setWarning(null);
      try {
        const res = await applyRegardingSelection(writeCtx, selection);
        if (!res.success) {
          setError(res.error ?? 'Could not file this connection.');
          return;
        }
        // Task 158 fix round 3 (item 4): the filing write's 409 refile_unfinished is no refusal — the filing was saved.
        if (res.documentsStillFiling) setWarning(`Confirmed. ${STILL_FILING_WARNING}`);
        const next = new Set(confirmedFields).add(field);
        setConfirmedFields(next);
        if (!(await maybeAdvanceStatus(next))) {
          // Fix round 1 (finding 3): a refused status leaves the slot unconfirmed.
          setConfirmedFields(confirmedFields);
          // Task 158 fix round 3 (item 3): the filing just written stands, so the form and the panel re-read it (as the
          // review panel's onAssociationsChanged does).
          await refreshForm();
          setReloadKey(k => k + 1);
          return;
        }
        await refreshForm();
        setReloadKey(k => k + 1);
      } catch (err) {
        setError(err instanceof Error ? err.message : 'Unexpected error while filing.');
      } finally {
        setBusy(false);
      }
    },
    [writeCtx, confirmedFields, maybeAdvanceStatus]
  );

  const handleConfirm = React.useCallback(
    (conn: Connection, chosen?: { targetEntity: string; targetId: string; targetName?: string }): void => {
      // The name the reader can read (never one recorded in the provenance); empty otherwise, never the id.
      const selection = chosen
        ? selectionFor(chosen.targetEntity, chosen.targetId)
        : selectionFor(conn.entity, conn.targetId);
      void fileSelection(conn.field, selection);
    },
    [fileSelection, selectionFor]
  );

  const handleAcceptAll = React.useCallback(
    (conns: Connection[]): void => {
      void (async () => {
        setBusy(true);
        setError(null);
        setNotice(null);
        setWarning(null);
        const next = new Set(confirmedFields);
        // Writes are additive (all typed lookups survive), but the denormalized
        // primary follows the LAST write. `conns` arrive in SLOT_META priority
        // order (Matter first); file in REVERSE so the highest-priority slot is
        // written last and owns the primary denorm fields (mirrors the engine's
        // priority-first primary selection).
        const ordered = [...conns].reverse();
        try {
          for (const conn of ordered) {
            const res = await applyRegardingSelection(writeCtx, selectionFor(conn.entity, conn.targetId));
            if (!res.success) {
              setError(res.error ?? `Could not file ${conn.slotLabel}.`);
              // Persist the successes so far so the UI reflects reality (W1).
              setConfirmedFields(next);
              return;
            }
            // Task 158 fix round 3 (item 4): the filing write's 409 refile_unfinished is no refusal — it was saved.
            if (res.documentsStillFiling) setWarning(`Confirmed. ${STILL_FILING_WARNING}`);
            next.add(conn.field);
          }
          setConfirmedFields(next);
          if (!(await maybeAdvanceStatus(next))) {
            // Fix round 1 (finding 3): a refused status leaves the slots unconfirmed.
            setConfirmedFields(confirmedFields);
            // Task 158 fix round 3 (item 3): the filings just written stand, so the form and the panel re-read them.
            await refreshForm();
            setReloadKey(k => k + 1);
            return;
          }
          await refreshForm();
          setReloadKey(k => k + 1);
        } catch (err) {
          setConfirmedFields(next);
          setError(err instanceof Error ? err.message : 'Unexpected error while filing.');
        } finally {
          setBusy(false);
        }
      })();
    },
    [writeCtx, confirmedFields, maybeAdvanceStatus, selectionFor]
  );

  const handleLinkAnother = React.useCallback(
    (entityType?: string): void => {
      // Shared cross-frame walker (task 081 / C-8). `any` view: the method is
      // invoked inside the async closure below, where the typeof guard's
      // narrowing of `xrm.Utility.lookupObjects` does not carry over.
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      const xrm = getXrm('lookupObjects') as any;
      if (typeof xrm?.Utility?.lookupObjects !== 'function') {
        setError('The record picker is unavailable in this host.');
        return;
      }
      // Type-first UX: when the reviewer picked a type from the menu, scope the
      // side-pane lookup to that single entity (skips the OOB type-picker screen).
      // No type = all-types fallback.
      const entityTypes = entityType ? [entityType] : TODO_REGARDING_CATALOG.map(c => c.entityType);
      void (async () => {
        try {
          // Invoke as a METHOD on Xrm.Utility — a detached reference
          // (`const f = xrm.Utility.lookupObjects; f(...)`) loses its `this` and
          // throws "Cannot read properties of undefined (reading '_clientApiExecutor')".
          const results = await xrm.Utility.lookupObjects({
            entityTypes,
            allowMultiSelect: false,
          });
          const picked = Array.isArray(results) ? results[0] : undefined;
          if (!picked?.id || !picked?.entityType) return;
          // Use the message's own lookup as the confirmed-fields key (a contact is its
          // sprk_regardingperson) so status-advance tracking matches the engine's slot fields.
          const field =
            COMMUNICATION_REGARDING_FIELDS.find(f => f.entityType === picked.entityType)?.field ??
            TODO_REGARDING_CATALOG.find(c => c.entityType === picked.entityType)?.lookupAttribute ??
            `sprk_regarding_${picked.entityType}`;
          await fileSelection(field, {
            entityType: picked.entityType,
            recordId: cleanGuid(String(picked.id)),
            recordName: typeof picked.name === 'string' ? picked.name : String(picked.id),
          });
        } catch (err) {
          console.warn('[CommunicationConnections] lookupObjects failed:', err);
        }
      })();
    },
    [fileSelection]
  );

  // Launch the create form for an AI-suggested type (e.g. "Create Matter"). R4 launches
  // the quick-create form; full create-and-link is the Notification-Spine project.
  const handleCreateType = React.useCallback((entityType: string): void => {
    // Shared cross-frame walker (task 081 / C-8).
    // `any` view: typed XrmContext does not declare the members used below.
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    const xrm = (getXrm('openForm') ?? getXrm('navigation')) as any;
    const onLaunchError = (err: unknown) => console.warn('[CommunicationConnections] create-type launch failed:', err);
    try {
      if (typeof xrm?.Navigation?.openForm === 'function') {
        Promise.resolve(xrm.Navigation.openForm({ entityName: entityType, useQuickCreateForm: true })).catch(
          onLaunchError
        );
      } else if (typeof xrm?.Navigation?.navigateTo === 'function') {
        // `createForm` OOB size (70%×80%) — this opens an entity CREATE form
        // (no entityId), the scenario createForm was named for (spec FR-11);
        // was an ad-hoc 60%×80% literal.
        Promise.resolve(
          xrm.Navigation.navigateTo(
            { pageType: 'entityrecord', entityName: entityType },
            { target: 2, width: OOB_MODAL_SIZES.createForm.width, height: OOB_MODAL_SIZES.createForm.height }
          )
        ).catch(onLaunchError);
      } else {
        setError('Create is unavailable in this host.');
      }
    } catch (err) {
      onLaunchError(err);
    }
  }, []);

  const handleSetPrimary = React.useCallback(
    (conn: Connection): void => {
      // The primary owns the denormalized Regarding Record fields. Re-filing the
      // (already-confirmed) target is idempotent for its typed lookup and points
      // the denorm fields at it — additive, so sibling associations are untouched.
      setPrimaryField(conn.field);
      void fileSelection(conn.field, selectionFor(conn.entity, conn.targetId));
    },
    [fileSelection, selectionFor]
  );

  const handleChange = React.useCallback((conn: Connection): void => {
    setOverrideConn(conn);
    setOverrideReason('');
  }, []);

  // Unlink ONE filed association (null exactly that entity's typed regarding lookup —
  // additive-safe, siblings untouched; NOT a clear-and-set). Drops it from the
  // confirmed set + clears the primary designation if it was primary.
  const handleUnlink = React.useCallback(
    (conn: Connection): void => {
      void (async () => {
        setBusy(true);
        setError(null);
        setWarning(null);
        try {
          const res = await unlinkRegarding(writeCtx, conn.entity);
          if (!res.success) {
            setError(res.error ?? 'Could not unlink this connection.');
            return;
          }
          // Task 158 fix round 3 (item 4): the unlink's 409 refile_unfinished is no refusal — the unlink was saved.
          if (res.documentsStillFiling) setWarning(`Unlinked. ${STILL_FILING_WARNING}`);
          setConfirmedFields(prev => {
            const nextSet = new Set(prev);
            nextSet.delete(conn.field);
            return nextSet;
          });
          setPrimaryField(prev => (prev === conn.field ? null : prev));
          await refreshForm();
          setReloadKey(k => k + 1);
        } catch (err) {
          setError(err instanceof Error ? err.message : 'Unexpected error while unlinking.');
        } finally {
          setBusy(false);
        }
      })();
    },
    [writeCtx]
  );

  const submitOverride = React.useCallback((): void => {
    const conn = overrideConn;
    if (!conn) return;
    const reason = overrideReason.trim();
    setOverrideConn(null);
    if (!reason || !provenanceRaw) return;
    void (async () => {
      const res = await persistOverrideReason(writeCtx, provenanceRaw, conn.field, reason, new Date().toISOString());
      if (!res.success) {
        setError(res.error ?? 'Could not save the override reason.');
        return;
      }
      await refreshForm();
    })();
  }, [overrideConn, overrideReason, provenanceRaw, writeCtx]);

  // Row-1 refresh button — stable callback wrapping the module-level helper.
  const handleRefreshClick = React.useCallback(() => {
    void handleRefreshInternal();
  }, []);

  // Row-2 record-number Link — opens the primary regarding record in a Dataverse
  // modal (Xrm.Navigation.navigateTo, target: 2), mirroring RegardingResolver's
  // number-hyperlink. Opening a related record is a VIEW action — safe even when
  // the number/name come straight from the denormalized fields. Defensive: unresolved
  // target or missing Xrm → warn + no-op; never throws to the host form.
  const handleRecordNumberClick = React.useCallback(
    (e: React.MouseEvent) => {
      e.preventDefault();
      // Prefer the primary FILED association's entity + id (the reliable target that
      // matches the Number/Name now shown on the card); fall back to the row's denormalized
      // URL / pair only when nothing is filed yet.
      void (async () => {
        const target = primaryFiled
          ? { entityName: primaryFiled.entity, entityId: cleanGuid(primaryFiled.targetId) }
          : await resolvePrimaryOpenTarget(primaryDenorm, context.webAPI as unknown as IRetrieveRecordWebApi);
        if (!target) {
          console.warn('[CommunicationConnections] Cannot open regarding record — no target resolved.');
          return;
        }
        // Shared cross-frame walker (task 081 / C-8).
        const xrm = getXrm('navigation');
        if (typeof xrm?.Navigation?.navigateTo !== 'function') {
          console.warn('[CommunicationConnections] Xrm.Navigation.navigateTo unavailable; cannot open record.');
          return;
        }
        try {
          // `record` OOB size (85%×85%) — record-modal-selection.md invariant;
          // was an ad-hoc 80%×80% literal.
          const result = xrm.Navigation.navigateTo(
            { pageType: 'entityrecord', entityName: target.entityName, entityId: target.entityId },
            { target: 2, width: OOB_MODAL_SIZES.record.width, height: OOB_MODAL_SIZES.record.height }
          );
          if (result && typeof result.catch === 'function') {
            result.catch((err: unknown) => console.warn('[CommunicationConnections] navigateTo rejected:', err));
          }
        } catch (err) {
          console.warn('[CommunicationConnections] navigateTo threw:', err);
        }
      })();
    },
    [primaryFiled, primaryDenorm, context.webAPI]
  );

  const hasNumber = typeof cardNumber === 'string' && cardNumber.trim().length > 0;
  const hasName = typeof cardName === 'string' && cardName.trim().length > 0 && !looksLikeGuid(cardName);

  return (
    <div className={s.root}>
      {error && (
        <div className={s.errorWrap}>
          <MessageBar intent="error">
            <MessageBarBody>{error}</MessageBarBody>
          </MessageBar>
        </div>
      )}
      {warning && (
        <div className={s.errorWrap}>
          <MessageBar intent="warning" data-testid="cc-still-filing-warning">
            <MessageBarBody>{warning}</MessageBarBody>
          </MessageBar>
        </div>
      )}
      {notice && (
        <div className={s.errorWrap}>
          <MessageBar intent="info" data-testid="cc-left-behind-notice">
            <MessageBarBody>{notice}</MessageBarBody>
          </MessageBar>
        </div>
      )}

      {/* Collapsed on-form card — RegardingResolver "RELATED RECORD" parity (task 131).
          Row 1: OOB-styled uppercase title (NOT clickable) + refresh + lookup icons.
          Row 2: 1fr:2fr Regarding Number (Link) / Regarding Name (Text) grid with
          OOB field labels; empty cells hide. The lookup icon is the ONLY modal opener. */}
      <div className={s.card} data-testid="cc-card">
        <div className={s.row1} data-testid="cc-row-1">
          <Text className={s.title} data-testid="cc-title">
            {title}
          </Text>
          {!readOnly && (
            <div className={s.row1Actions}>
              <Toolbar className={s.refreshToolbar} size="small" aria-label="Connection actions">
                <Tooltip content="Refresh form" relationship="label" withArrow>
                  <ToolbarButton
                    icon={<ArrowClockwiseRegular />}
                    aria-label="Refresh form"
                    data-testid="cc-refresh"
                    onClick={handleRefreshClick}
                  />
                </Tooltip>
                <Tooltip content="Review connections" relationship="label" withArrow>
                  <ToolbarButton
                    icon={<Search20Regular className={s.lookupIcon} />}
                    aria-label="Review connections"
                    data-testid="cc-lookup"
                    onClick={() => setModalOpen(true)}
                  />
                </Tooltip>
              </Toolbar>
            </div>
          )}
        </div>

        <div className={s.row2} data-testid="cc-row-2">
          {hasNumber && (
            <div className={s.numberCell} data-testid="cc-number-cell">
              <Text className={s.fieldLabel}>Regarding Number</Text>
              <Link
                className={s.recordNumber}
                role="link"
                data-testid="cc-record-number"
                onClick={handleRecordNumberClick}
              >
                {cardNumber}
              </Link>
            </div>
          )}
          {hasName && (
            <div className={s.nameCell} data-testid="cc-name-cell">
              <Text className={s.fieldLabel}>Regarding Name</Text>
              <Text className={s.recordName} data-testid="cc-record-name">
                {cardName}
              </Text>
            </div>
          )}
        </div>

        {showVersionFooter && (
          <div className={s.footer} data-testid="cc-footer">
            <Text className={s.versionText}>v{version}</Text>
          </div>
        )}
      </div>

      {/* Review / reconcile modal — the full connections surface. */}
      <Dialog open={modalOpen} onOpenChange={(_, d) => setModalOpen(d.open)}>
        <DialogSurface className={s.modalSurface}>
          <DialogBody className={s.modalBody}>
            <DialogTitle
              className={s.sectionHeader}
              action={
                <Button
                  appearance="subtle"
                  aria-label="Close"
                  icon={<Dismiss24Regular />}
                  onClick={() => setModalOpen(false)}
                />
              }
            >
              {title}
            </DialogTitle>
            <DialogContent className={s.modalContent}>
              <ConnectionsEditor
                record={record}
                provenance={provenance}
                layout="rail"
                readOnly={readOnly}
                busy={busy}
                confirmedFields={confirmedFields}
                primaryField={primaryField ?? undefined}
                resolveDisplay={resolveDisplay}
                filedAssociations={filedAssociations}
                onConfirm={handleConfirm}
                onAcceptAll={handleAcceptAll}
                onChange={handleChange}
                onSetPrimary={handleSetPrimary}
                onUnlink={handleUnlink}
                onLinkAnother={handleLinkAnother}
                onCreateType={handleCreateType}
              />
            </DialogContent>
            <DialogActions className={s.modalFooter}>
              <Button appearance="primary" onClick={() => setModalOpen(false)}>
                Save
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>

      <Dialog open={overrideConn !== null} onOpenChange={(_, d) => !d.open && setOverrideConn(null)}>
        <DialogSurface>
          <DialogBody>
            <DialogTitle>Change {overrideConn?.slotLabel} connection</DialogTitle>
            <DialogContent>
              <Text block className={s.dialogHint}>
                Tell us why the suggested {overrideConn?.slotLabel} isn&apos;t right (captured as a feedback signal).
                Use “Link another record…” to file a different one.
              </Text>
              <Textarea
                value={overrideReason}
                onChange={(_, d) => setOverrideReason(d.value)}
                placeholder="e.g. wrong matter — this belongs to the Henderson engagement"
                resize="vertical"
              />
            </DialogContent>
            <DialogActions>
              <Button appearance="secondary" onClick={() => setOverrideConn(null)}>
                Cancel
              </Button>
              <Button appearance="primary" disabled={!overrideReason.trim()} onClick={submitOverride}>
                Save reason
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
    </div>
  );
};
