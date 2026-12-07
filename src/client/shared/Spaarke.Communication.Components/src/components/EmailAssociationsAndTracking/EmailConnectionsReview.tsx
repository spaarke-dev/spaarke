/**
 * EmailConnectionsReview.tsx — the reading-pane ASSOCIATION RESOLVER (email-
 * communication-solution-r5, single-primary reading-pane redesign 2026-07-29).
 *
 * Redesign goal (owner-locked): the reading pane makes exactly ONE primary
 * association per email — the record that owns the denormalized
 * `sprk_regardingrecord*` fields ("model A": the UI sets the single primary; the
 * engine's multi-lookup auto-writes are unchanged). One section, three states,
 * keyed to the section status dot:
 *   - 🔴 REQUIRES REVIEW    — no engine auto-match. Top-3 candidate cards (always
 *     3 slots; a slot is blank when its candidate is < 70%). Click a card to
 *     select it → [✓ Confirm] appears directly BENEATH that card. Or "Link
 *     another record" — a card-styled tile whose single click opens the
 *     record-type dropdown directly, then the host's polymorphic lookup dialog
 *     (all regarding targets; reuses the shared picker's `getXrmForPicker` bridge).
 *   - 🟡 NEEDS CONFIRMATION — the engine auto-matched (100% / autoFiled) and wrote
 *     the denorm primary; the top card is GREEN and pre-selected, but a human must
 *     Confirm (or switch to another candidate — downgrade allowed).
 *   - 🟢 CONFIRMED          — a human confirmed the primary. A "{Type}: {number}"
 *     chip with a remove (×); removing returns to candidate selection.
 *
 * WRITE PATH (binding MUST): confirm / switch / link-another persist via the
 * task-020 ADDITIVE `applyRegardingSelection` (which writes the chosen typed
 * lookup + all five denorm `sprk_regardingrecord*` fields), then
 * `advanceAssociationStatus` marks the record Resolved (→ green) through the BFF
 * (task 158 part 3c: a refusal is shown and the panel stays unconfirmed; documents
 * the reviewer could not change are counted in the success message). Remove calls
 * `unlinkRegarding` (nulls exactly the one primary lookup). No text-search write
 * path; the connection model is the shared `derivePrimaryReview` (no client-side
 * recompute of engine decisions; ADR-045). Fluent v9 tokens only (ADR-021,
 * dark-mode correct). No `as React.ComponentType` cast (NFR-05).
 *
 * DISPLAY VALUES: candidate names are resolved through the reader's own access;
 * provenance tokens are not a source of display values. The candidates' names and
 * numbers are read through `writeContext.webApi` (`useCandidateDisplayValues`); a
 * candidate the reader cannot read shows its record type only.
 */
import * as React from 'react';
import { MessageBar, MessageBarBody, MessageBarActions, Button, mergeClasses } from '@fluentui/react-components';
import { Search20Regular, DocumentAdd20Regular, ArrowUndo16Regular } from '@fluentui/react-icons';
import { getXrmForPicker, SprkModal, cleanGuid, RowActionMenu } from '@spaarke/ui-components';
import {
  derivePrimaryReview,
  applyCandidateDisplayValues,
  looksLikeGuid,
  applyRegardingSelection,
  advanceAssociationStatus,
  clearPrimaryRegarding,
  resetAssociationStatus,
  leftBehindNotice,
  STILL_FILING_WARNING,
  type PrimaryCandidate,
} from '../../logic/connections';
import type { EmailConnectionsReviewProps } from './EmailAssociationsAndTracking.types';
import { useConnectionsReviewStyles } from './EmailConnectionsReview.styles';
import { DEFAULT_LINK_CATALOG } from './EmailConnectionsReview.helpers';
import { CandidateCard, BlankCard, candidateDisplay } from './EmailConnectionsReviewRows';
import { useCandidateDisplayValues } from './useCandidateDisplayValues';

const candidateKey = (c: Pick<PrimaryCandidate, 'entity' | 'targetId'>): string =>
  `${c.entity}:${cleanGuid(c.targetId)}`;

// `sprk_associationstatus` = Resolved (task 002 verified integer).
const RESOLVED_STATUS = 100000000;

export function EmailConnectionsReview(props: EmailConnectionsReviewProps): React.ReactElement {
  const {
    communicationId,
    associationStatus,
    associationProvenanceJson,
    regardingRecordName,
    regardingRecordNumber,
    regardingRecordType,
    regardingRecordId,
    filedAssociations = [],
    writeContext,
    linkAnotherCatalog,
    readOnly = false,
    variant = 'default',
    onAssociationsChanged,
    onCreateNewRecord,
    onLaunchCreateRecord,
  } = props;
  const s = useConnectionsReviewStyles();
  const reconcile = variant === 'reconcile';

  const [selectedKey, setSelectedKey] = React.useState<string | undefined>(undefined);
  const [busy, setBusy] = React.useState(false);
  const [error, setError] = React.useState<string | null>(null);
  // Task 158 part 3c: the Confirm's success note — set only when some of the email's documents stayed where they were.
  const [notice, setNotice] = React.useState<string | null>(null);
  // Task 158 fix round 1 (finding 2): saved, but some of the email's documents are still being filed.
  const [warning, setWarning] = React.useState<string | null>(null);
  // Task 158 fix round 1 (finding 4c): the Undo cleared the filing but could not reset the status — the status to retry.
  const [statusResetRetry, setStatusResetRetry] = React.useState<{ prior: number | null } | null>(null);
  // Task 158 part 3c (uac-r2 condition b): the status each email had before this panel confirmed it (Suggested, Pending
  // Review, ...), so its Undo restores that value. An email confirmed elsewhere has no entry: its Undo sends null.
  const priorStatusByEmail = React.useRef(new Map<string, number | null>());
  // Item 5 (owner UAT 2026-08-19): records the reviewer picks via "Look up another record"
  // are ADDED to the candidate list as confirmable cards (not auto-filed) — the reviewer
  // clicks Confirm to file. Per-email; reset on selection change.
  const [addedCandidates, setAddedCandidates] = React.useState<PrimaryCandidate[]>([]);
  // R3-CARD-2: the "See all" modal listing EVERY above-floor candidate (the strip caps
  // at top-3). Per-email; closed on selection change.
  const [seeAllOpen, setSeeAllOpen] = React.useState(false);

  // Session-local review state is per-selected-email — reset on selection change.
  React.useEffect(() => {
    setSelectedKey(undefined);
    setError(null);
    setNotice(null);
    setWarning(null);
    setStatusResetRetry(null);
    setAddedCandidates([]);
    setSeeAllOpen(false);
  }, [communicationId]);

  // SAME data path as the engine (no client recompute; ADR-045).
  const baseModel = React.useMemo(
    () =>
      derivePrimaryReview(associationProvenanceJson, associationStatus, filedAssociations, {
        recordName: regardingRecordName,
        recordNumber: regardingRecordNumber,
        recordTypeLabel: regardingRecordType,
        recordId: regardingRecordId,
      }),
    [
      associationProvenanceJson,
      associationStatus,
      filedAssociations,
      regardingRecordName,
      regardingRecordNumber,
      regardingRecordType,
      regardingRecordId,
    ]
  );
  // Display values through the reader's own access: every candidate the panel can show (and the primary).
  const displayTargets = React.useMemo(
    () =>
      [...baseModel.allCandidates, ...(baseModel.primary ? [baseModel.primary] : [])]
        .filter(c => c.access !== undefined && !!c.entity && !!c.targetId)
        .map(c => ({ entity: c.entity, id: c.targetId })),
    [baseModel]
  );
  const displayValues = useCandidateDisplayValues(writeContext.webApi, displayTargets);
  const model = React.useMemo(() => applyCandidateDisplayValues(baseModel, displayValues), [baseModel, displayValues]);

  const catalog = linkAnotherCatalog ?? DEFAULT_LINK_CATALOG;
  // The record-type picker's items, one per catalog entry; the item key is the entity logical name (C-9: rendered by
  // the shared RowActionMenu).
  const linkMenuActions = catalog.map(entry => ({
    key: entry.logicalName,
    label: entry.displayName,
    testId: `link-another-record-item-${entry.logicalName}`,
  }));

  // Highlight the confirmed (🟢) or auto-matched (🟡) primary card green; a user
  // pick highlights blue. The confirmed primary already owns the denorm fields, so
  // it shows NO Confirm button (that primary's chip + Remove live in the section
  // header — the reviewer switches by picking a different card here).
  const greenKey = model.primary ? candidateKey(model.primary) : undefined;
  const confirmedKey = model.state === 'confirmed' && model.primary ? candidateKey(model.primary) : undefined;
  const activeSelectedKey = selectedKey ?? greenKey;
  // Item 5: the rendered candidate list = engine candidates + reviewer-added lookups
  // (deduped). An added record that later becomes the primary is already de-duplicated
  // against the engine set by key.
  const shownCandidates = React.useMemo(() => {
    const seen = new Set(model.candidates.map(candidateKey));
    return [...model.candidates, ...addedCandidates.filter(c => !seen.has(candidateKey(c)))];
  }, [model.candidates, addedCandidates]);
  // R3-CARD-2: the FULL candidate set the "See all" modal renders — every above-floor
  // engine candidate (not just the strip's top-3) plus any reviewer-added lookups, deduped.
  const allShownCandidates = React.useMemo(() => {
    const seen = new Set(model.allCandidates.map(candidateKey));
    return [...model.allCandidates, ...addedCandidates.filter(c => !seen.has(candidateKey(c)))];
  }, [model.allCandidates, addedCandidates]);
  // Candidates the strip hides behind the top-3 cap — the reason "See all" exists.
  const hiddenCandidateCount = allShownCandidates.length - shownCandidates.length;
  // Item 2f: in the reconcile variant the primary now renders as a green candidate
  // card carrying its OWN Undo button — so the filed-banner's Undo is redundant and
  // is only shown for a primary NOT represented among the cards (a denorm-only /
  // manual "Link another" record has no provenance candidate to render as a card).
  const primaryInCards = !!greenKey && shownCandidates.some(c => candidateKey(c) === greenKey);
  // Confirmed → the primary is the header chip, so the cards row shows ONLY the
  // "Link another record" tile (owner UAT 2026-07-31).
  const isConfirmed = model.state === 'confirmed';
  // Reconcile-variant "Filed to …" banner label — the confirmed primary's name
  // (with its record number when known); the type alone when the name is withheld or only an id.
  const primaryDisplay = model.primary ? candidateDisplay(model.primary) : undefined;
  const filedName =
    model.primary && primaryDisplay && !primaryDisplay.withheld && !looksLikeGuid(model.primary.targetName)
      ? model.primary.targetName
      : (primaryDisplay?.typeLabel ?? '');
  const filedLabel = primaryDisplay?.displayNumber ? `${filedName} (${primaryDisplay.displayNumber})` : filedName;

  const confirmCandidate = React.useCallback(
    async (c: PrimaryCandidate): Promise<void> => {
      setBusy(true);
      setError(null);
      setNotice(null);
      setWarning(null);
      setStatusResetRetry(null);
      // The status the panel knew before this Confirm, for the Undo (only an unconfirmed one: a re-confirm keeps the first).
      // Task 158 fix round 1 (finding 2): recorded BEFORE the call, so a Confirm the BFF saved with some documents still
      // being filed (no refusal) has it too; a real refusal takes it back.
      const statusBefore = associationStatus;
      const recordsPrior = statusBefore !== RESOLVED_STATUS && !priorStatusByEmail.current.has(communicationId);
      if (recordsPrior) {
        priorStatusByEmail.current.set(communicationId, statusBefore ?? null);
      }
      try {
        const res = await applyRegardingSelection(writeContext, {
          entityType: c.entity,
          recordId: c.targetId,
          // Provenance stores ids, not display values: an unresolved candidate's name is its id, never a regarding name.
          recordName: looksLikeGuid(c.targetName) ? '' : c.targetName,
        });
        if (!res.success) {
          if (recordsPrior) priorStatusByEmail.current.delete(communicationId);
          setError(res.error ?? 'Could not file this association.');
          return;
        }
        const confirmed = await advanceAssociationStatus(writeContext);
        if (!confirmed.success) {
          // Task 158 part 3c: the BFF refused the Confirm (400, 403, 404, or a 409 other than refile_unfinished) — nothing was
          // confirmed. The filing just written stands, so the host re-reads it, but the panel stays unconfirmed and shows the
          // server's words.
          if (recordsPrior) priorStatusByEmail.current.delete(communicationId);
          setError(
            `The record was filed, but the association could not be confirmed: ${confirmed.error ?? 'the status was not saved.'}`
          );
          onAssociationsChanged?.();
          return;
        }
        if (typeof confirmed.documentsLeftBehind === 'number' && confirmed.documentsLeftBehind > 0) {
          setNotice(leftBehindNotice(confirmed.documentsLeftBehind));
        }
        // Fix round 3 (item 4): the filing write's own 409 refile_unfinished is no refusal either — the filing was saved.
        if (confirmed.documentsStillFiling || res.documentsStillFiling) {
          // Fix round 1 (finding 2): the Confirm was saved; the panel shows it confirmed, with this warning.
          setWarning(`Confirmed. ${STILL_FILING_WARNING}`);
        }
        // FR-A4 (R-1): fire-and-forget affinity learning — a HUMAN confirmed this email is regarding
        // c.entity:c.targetId. Host-injected (ADR-012); a no-op when unwired. Best-effort: the impl swallows
        // its own errors, so this never blocks or fails the confirmation the user just made.
        writeContext.recordAffinity?.(c.entity, c.targetId);
        setSelectedKey(undefined);
        onAssociationsChanged?.();
      } catch (err) {
        setError(err instanceof Error ? err.message : 'Unexpected error while filing.');
      } finally {
        setBusy(false);
      }
    },
    [writeContext, onAssociationsChanged, associationStatus, communicationId]
  );

  // Reconcile variant — per-line UNDO of the confirmed primary (owner UAT 2026-08-14).
  // Unfiles the association via the shipped `clearPrimaryRegarding` (nulls the typed lookup +
  // the denorm fields + resets `sprk_associationstatus`), returning the row to Needs-review.
  // Task 158 part 3c: the status goes back to the one this panel saw before its Confirm, or null when it did not see
  // one (confirmed elsewhere). Fix round 1 (finding 4d; uac-r2 Undo ruling Q1): the filing is cleared first, while the
  // email is still confirmed, so the email's documents that follow it (its archive, its attachments, the documents saved
  // under the archive) are un-filed with it; documents linked to it by hand are not moved, and a document the person
  // cannot change stays where it is and is counted. Then the status is reset; if that fails, the filing stays cleared and
  // the panel offers a retry of the status reset (never a success).
  // `onAssociationsChanged` re-derives the gate so Fields/Tasks re-lock. Best-effort with
  // an inline error on failure.
  const handleUndoPrimary = React.useCallback(async (): Promise<void> => {
    if (!model.primary) return;
    setBusy(true);
    setError(null);
    setNotice(null);
    setWarning(null);
    setStatusResetRetry(null);
    try {
      const prior = priorStatusByEmail.current.get(communicationId) ?? null;
      const res = await clearPrimaryRegarding(writeContext, model.primary.entity ?? '', undefined, prior);
      if (!res.success) {
        setError(res.error ?? 'Could not undo this association.');
        if (res.filingClearedStatusNotReset) {
          setStatusResetRetry({ prior });
          onAssociationsChanged?.();
        }
        return;
      }
      priorStatusByEmail.current.delete(communicationId);
      if (typeof res.documentsLeftBehind === 'number' && res.documentsLeftBehind > 0) {
        setNotice(leftBehindNotice(res.documentsLeftBehind, 'Undone'));
      }
      if (res.documentsStillFiling) setWarning(`Undone. ${STILL_FILING_WARNING}`);
      setSelectedKey(undefined);
      onAssociationsChanged?.();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Unexpected error while undoing.');
    } finally {
      setBusy(false);
    }
  }, [model.primary, writeContext, onAssociationsChanged, communicationId]);

  // Task 158 fix round 1 (finding 4c): the retry an Undo offers when it cleared the filing but could not reset the status.
  const handleRetryStatusReset = React.useCallback(async (): Promise<void> => {
    if (!statusResetRetry) return;
    setBusy(true);
    setError(null);
    try {
      const res = await resetAssociationStatus(writeContext, statusResetRetry.prior);
      if (!res.success) {
        setError(res.error ?? 'The review status was not reset.');
        return;
      }
      setStatusResetRetry(null);
      priorStatusByEmail.current.delete(communicationId);
      if (res.documentsStillFiling) setWarning(`Undone. ${STILL_FILING_WARNING}`);
      setSelectedKey(undefined);
      onAssociationsChanged?.();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Unexpected error while resetting the review status.');
    } finally {
      setBusy(false);
    }
  }, [statusResetRetry, writeContext, onAssociationsChanged, communicationId]);

  // "New record" (task 064, E1b) → the host opens Quick Start / a Create*Wizard and
  // resolves with the created record's ref (or null when cancelled). A created ref is
  // filed as the confirmed regarding via the SAME additive `confirmCandidate` →
  // `applyRegardingSelection` path a picked record uses (no second write path; NFR-10).
  // The subsequent `onAssociationsChanged` (inside confirmCandidate) re-scopes Fields/Tasks.
  // Falls back to the fire-and-forget `onCreateNewRecord` when no launcher is wired.
  const handleCreateNew = React.useCallback(async (): Promise<void> => {
    if (!onLaunchCreateRecord) {
      onCreateNewRecord?.();
      return;
    }
    setError(null);
    try {
      const ref = await onLaunchCreateRecord();
      if (!ref) return; // user cancelled the wizard — no write
      await confirmCandidate({
        entity: ref.entityType,
        targetId: ref.id,
        targetName: ref.name ?? '',
        confidence: 1,
      });
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not create and file the new record.');
    }
  }, [onLaunchCreateRecord, onCreateNewRecord, confirmCandidate]);

  // "Link another record" → SINGLE click opens the record-type dropdown directly
  // (owner UAT #6). Picking a type opens the host's polymorphic lookup dialog
  // (`Xrm.Utility.lookupObjects`, reused via the shared picker's `getXrmForPicker`
  // bridge). In a non-MDA / dev host that bridge is absent, so the lookup no-ops
  // (expected). A picked record is filed via the same additive confirm path.
  const handleLinkPick = React.useCallback(async (entityType: string): Promise<void> => {
    setError(null);
    try {
      const xrm = getXrmForPicker();
      if (!xrm?.Utility?.lookupObjects) return; // dev/non-MDA host — no-op (expected)
      const results = await xrm.Utility.lookupObjects({
        entityTypes: [entityType],
        defaultEntityType: entityType,
        allowMultiSelect: false,
      });
      if (!results || results.length === 0) return; // user cancelled
      const picked = results[0];
      // Item 5: ADD the picked record to the candidate list (deduped) as a confirmable
      // card + select it — the reviewer clicks Confirm to file it (no auto-write here).
      const cand: PrimaryCandidate = {
        entity: entityType,
        targetId: cleanGuid(picked.id),
        targetName: picked.name,
        confidence: 1,
      };
      const key = candidateKey(cand);
      setAddedCandidates(prev => (prev.some(c => candidateKey(c) === key) ? prev : [...prev, cand]));
      setSelectedKey(key);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not open the record picker.');
    }
  }, []);

  return (
    <div className={reconcile ? mergeClasses(s.root, s.reconcilePad) : s.root} data-testid="email-connections-review">
      {error && (
        <MessageBar intent="error">
          <MessageBarBody>{error}</MessageBarBody>
          {statusResetRetry && (
            <MessageBarActions>
              <Button
                size="small"
                disabled={busy}
                onClick={() => void handleRetryStatusReset()}
                data-testid="association-status-reset-retry"
              >
                Retry
              </Button>
            </MessageBarActions>
          )}
        </MessageBar>
      )}
      {notice && !error && (
        <MessageBar intent="success" data-testid="association-confirm-notice">
          <MessageBarBody>{notice}</MessageBarBody>
        </MessageBar>
      )}
      {warning && !error && (
        <MessageBar intent="warning" data-testid="association-still-filing-warning">
          <MessageBarBody>{warning}</MessageBarBody>
        </MessageBar>
      )}

      {/* Reconcile variant (owner UAT round-3 2026-08-13) — "Filed to …" success
          banner once a primary is confirmed. The reconciliation browse tab renders
          NO confirmed chip of its own, so this banner is the filed-state feedback
          the reviewer sees (matches the Pillar E prototype's Related-to banner). */}
      {reconcile && isConfirmed && model.primary && (
        <MessageBar intent="success" data-testid="association-filed-banner">
          <MessageBarBody>
            Filed to <strong>{filedLabel}</strong>. Switch below, or move to Fields / Tasks to continue.
          </MessageBarBody>
          {!readOnly && !primaryInCards && (
            <MessageBarActions>
              <Button
                size="small"
                appearance="secondary"
                icon={<ArrowUndo16Regular />}
                disabled={busy}
                onClick={() => void handleUndoPrimary()}
                data-testid="association-undo"
              >
                Undo
              </Button>
            </MessageBarActions>
          )}
        </MessageBar>
      )}

      {/* Candidate cards + the "Link another record" tile share ONE grid, so the link
          tile sits directly AFTER the last card. Card set depends on state (owner UAT
          2026-07-31):
            • confirmed  → NO candidate cards (the confirmed record is the header chip);
              only "Link another record" shows.
            • has matches → only the actual candidate cards (no "No confident match"
              filler slots).
            • no matches → a single "No confident match" card.
          The "Link another record" tile renders in every non-read-only state. */}
      <div className={reconcile ? s.cardsStack : s.cards}>
        {/* Reconcile variant (owner UAT 2026-08-19, item 2f): candidate cards STAY
            visible even after a match/confirm so the reviewer can SWITCH the
            association — the current primary (🟡 auto-matched or 🟢 confirmed) card
            shows an Undo button, every other candidate keeps a Confirm (switch)
            button. The default (email-form) variant keeps its confirmed-chip-in-header
            behavior (cards hidden once confirmed). */}
        {(reconcile || !isConfirmed) &&
          (shownCandidates.length > 0 ? (
            shownCandidates.map(c => {
              const k = candidateKey(c);
              const isGreen = k === greenKey;
              const isSelected = k === activeSelectedKey;
              return (
                <CandidateCard
                  key={k}
                  candidate={c}
                  selected={isSelected || isGreen}
                  tone={isGreen ? 'primary' : 'select'}
                  showConfirm={isSelected && k !== confirmedKey}
                  compact={reconcile}
                  busy={busy}
                  readOnly={readOnly}
                  onSelect={() => setSelectedKey(k)}
                  onConfirm={() => void confirmCandidate(c)}
                  onUndo={() => void handleUndoPrimary()}
                  s={s}
                />
              );
            })
          ) : (
            <BlankCard key="blank" s={s} />
          ))}

        {/* Default variant — "Link another record" as a card TILE (a VISUAL SIBLING
            of the candidate cards; owner UAT 2026-07-31 #5/#6). The reconcile variant
            renders this as a labelled field BELOW the grid instead (see below). */}
        {!reconcile && !readOnly && (
          <div className={s.cardCell}>
            <RowActionMenu
              positioning="below-start"
              trigger={
                <button type="button" className={s.linkCard} disabled={busy} data-testid="link-another-record">
                  <span className={s.linkCardLabel}>Link another record</span>
                  <span className={s.linkCardIconRow}>
                    <Search20Regular className={s.linkCardIcon} aria-hidden="true" />
                  </span>
                </button>
              }
              groups={[linkMenuActions]}
              onAction={logicalName => void handleLinkPick(logicalName)}
            />
          </div>
        )}

        {/* Default variant — "New record" as a card tile (see reconcile full-width
            button below). Rendered ONLY when the host wires a create-new launcher. */}
        {!reconcile && (onLaunchCreateRecord || onCreateNewRecord) && !readOnly && (
          <div className={s.cardCell}>
            <button
              type="button"
              className={s.linkCard}
              disabled={busy}
              onClick={() => void handleCreateNew()}
              data-testid="create-new-record"
            >
              <span className={s.linkCardLabel}>New record</span>
              <span className={s.linkCardIconRow}>
                <DocumentAdd20Regular className={s.linkCardIcon} aria-hidden="true" />
              </span>
            </button>
          </div>
        )}
      </div>

      {/* R3-CARD-2: the strip caps at the top-3 candidates, so a genuine 4th+ match
          (e.g. PAT-942404 at 96.5%) sits off-strip. When more above-floor candidates
          exist than the strip shows, offer "See all (N)" → a modal listing EVERY
          candidate, each still confirmable. Only where the cards themselves render. */}
      {(reconcile || !isConfirmed) && hiddenCandidateCount > 0 && (
        <Button
          className={s.seeAllBtn}
          appearance="transparent"
          size="small"
          onClick={() => setSeeAllOpen(true)}
          data-testid="see-all-candidates"
        >
          See all ({allShownCandidates.length})
        </Button>
      )}

      {/* Reconcile variant — "Look up another record" as a LABELLED FIELD (owner UAT
          round-3: "lookup record as more of a field"). A single click on the field
          opens the record-type menu → the host's polymorphic lookup dialog (same
          `handleLinkPick` path the default tile uses). */}
      {reconcile && !readOnly && (
        <div className={s.lookupField}>
          {/* Item 4 (owner UAT 2026-08-19): no separate label — the prompt lives inside
              the field as placeholder text ("Look up another record"). */}
          <RowActionMenu
            positioning="below-start"
            trigger={
              <button
                type="button"
                className={s.lookupControl}
                disabled={busy}
                data-testid="link-another-record"
                aria-label="Look up another record"
              >
                <span className={s.lookupPlaceholder}>Look up another record</span>
                <Search20Regular className={s.lookupControlIcon} aria-hidden="true" />
              </button>
            }
            groups={[linkMenuActions]}
            onAction={logicalName => void handleLinkPick(logicalName)}
          />
        </div>
      )}

      {/* Reconcile variant — "New record" as a FULL-WIDTH button (owner UAT round-3:
          "+New record as a full width button"). Same additive create-and-file path. */}
      {reconcile && (onLaunchCreateRecord || onCreateNewRecord) && !readOnly && (
        <Button
          className={s.newRecordFullWidth}
          appearance="secondary"
          icon={<DocumentAdd20Regular />}
          disabled={busy}
          onClick={() => void handleCreateNew()}
          data-testid="create-new-record"
        >
          New record
        </Button>
      )}

      {/* R3-CARD-2 — the "See all" modal. Lists EVERY above-floor candidate (the strip's
          hidden 4th+ included) as compact rows; each carries its own Confirm (or Undo for
          the current primary) and files through the SAME `confirmCandidate` /
          `handleUndoPrimary` write path the strip uses (no second write path; NFR-10).
          Filing closes the modal — the result (or any error) surfaces in the main view. */}
      <SprkModal
        open={seeAllOpen}
        onClose={() => setSeeAllOpen(false)}
        title="All matching records"
        size="sm"
        dismiss="light"
        footerStart={
          <Button appearance="secondary" onClick={() => setSeeAllOpen(false)} data-testid="see-all-close">
            Close
          </Button>
        }
      >
        <div className={s.seeAllList} data-testid="see-all-candidates-modal">
          {allShownCandidates.map(c => {
            const k = candidateKey(c);
            const isGreen = k === greenKey;
            const isSelected = k === activeSelectedKey;
            return (
              <CandidateCard
                key={k}
                candidate={c}
                selected={isSelected || isGreen}
                tone={isGreen ? 'primary' : 'select'}
                showConfirm={false}
                compact
                busy={busy}
                readOnly={readOnly}
                onSelect={() => setSelectedKey(k)}
                onConfirm={() => {
                  setSeeAllOpen(false);
                  void confirmCandidate(c);
                }}
                onUndo={() => {
                  setSeeAllOpen(false);
                  void handleUndoPrimary();
                }}
                s={s}
              />
            );
          })}
        </div>
      </SprkModal>
    </div>
  );
}
