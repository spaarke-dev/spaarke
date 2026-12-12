/**
 * Row-level sub-components for the reading-pane ASSOCIATION RESOLVER (email-
 * communication-solution-r5, single-primary reading-pane redesign 2026-07-29).
 * The resolver makes ONE primary association across three states; these are the
 * shared building blocks:
 *
 *   - `CandidateCard` — a 2-line candidate card: line 1 `{REC#} : {name}` + a
 *     right-aligned match-% tag; line 2 the plain-English match reason. Clicking
 *     the card selects it (radio semantics); the parent renders the `Confirm`
 *     button directly BENEATH the selected card via the `showConfirm` slot. The
 *     auto-matched primary (needs-confirmation) renders green (`tone="primary"`).
 *     The `{REC#}` is a link that opens the record in a new tab (task 153).
 *     Candidate names are resolved through the reader's own access; provenance
 *     tokens are not a source of display values. A candidate the reader cannot
 *     read shows its record type only (no name, number or link); one still being
 *     resolved shows its type and a spinner.
 *   - `BlankCard`     — an empty slot for a candidate below the 70% floor.
 *   - `ConfirmedChip` — the confirmed primary as a "{Type}: {number}" chip with a
 *     remove (×) that returns the reviewer to candidate selection.
 *
 * Every % is REAL (from `sprk_associationprovenance` confidence) and is always
 * paired with its *why*. All writes are orchestrated by the parent
 * `EmailConnectionsReview` (it owns `applyRegardingSelection` / `unlinkRegarding`)
 * and handed down as callbacks. Fluent v9 tokens only (ADR-021, dark-mode
 * correct). No `as React.ComponentType` cast (NFR-05).
 */
import * as React from 'react';
import { mergeClasses, Text, Button, Tooltip, Spinner } from '@fluentui/react-components';
import { Checkmark16Filled, Dismiss12Regular, ArrowUndo16Regular } from '@fluentui/react-icons';
import { buildRecordUrl, buildRegardingRecordUrl } from '@spaarke/ui-components';
import { entityLabel, looksLikeGuid, type PrimaryCandidate } from '../../logic/connections';
import type { ConnectionsReviewStyles } from './EmailConnectionsReview.styles';

function pct(confidence: number): string {
  return `${Math.round(confidence * 100)}%`;
}

/** What a candidate card (or the confirmed chip / filed banner) shows for a candidate. */
export interface CandidateDisplay {
  /** The record type ("Matter"). */
  typeLabel: string;
  /** The title: the record name, else the type (or, on the legacy id path, the match reason). */
  displayName: string;
  /** The record number, only when the candidate's values may be shown. */
  displayNumber?: string | undefined;
  /** Name, number and link are withheld: the values are not resolved yet, or the reader cannot read the record. */
  withheld: boolean;
  /** The values are still being resolved through the reader's own access. */
  pending: boolean;
  /** Whether the match-reason line shows under the title (it is not already the title). */
  showReason: boolean;
}

/**
 * The display of a candidate. Only a `'written'` (written regarding), `'readable'` (resolved through the reader's own
 * access) or host-supplied candidate shows a name and number; a `'pending'` or `'unreadable'` one shows its type only.
 */
export function candidateDisplay(candidate: PrimaryCandidate): CandidateDisplay {
  const typeLabel = candidate.typeLabel ?? (candidate.entity ? entityLabel(candidate.entity) : 'Record');
  const pending = candidate.access === 'pending';
  const withheld = pending || candidate.access === 'unreadable';
  if (withheld) {
    return { typeLabel, displayName: typeLabel, withheld, pending, showReason: !!candidate.matchReason };
  }
  const hasName = !!candidate.targetName && !looksLikeGuid(candidate.targetName);
  if (hasName) {
    return {
      typeLabel,
      displayName: candidate.targetName,
      displayNumber: candidate.recordNumber,
      withheld,
      pending,
      showReason: !!candidate.matchReason,
    };
  }
  if (candidate.access === 'readable') {
    // Readable, but its table names no display column: the type, with the number the reader can see.
    return {
      typeLabel,
      displayName: typeLabel,
      displayNumber: candidate.recordNumber,
      withheld,
      pending,
      showReason: !!candidate.matchReason,
    };
  }
  // R3-CARD-1: a name that is only the id — show the match reason (or the type) instead of an opaque GUID.
  return { typeLabel, displayName: candidate.matchReason ?? typeLabel, withheld, pending, showReason: false };
}

/**
 * The URL that opens a candidate's record (task 153), or `undefined` when its table name or id is not valid — then the
 * number stays plain text. `buildRegardingRecordUrl` validates both (ADR-044 canonical GUID); `buildRecordUrl` gives the
 * absolute URL in the current Spaarke app (Xrm `clientUrl` + the page's `appid`), falling back to a relative one.
 */
function candidateRecordHref(candidate: PrimaryCandidate): string | undefined {
  if (!buildRegardingRecordUrl(candidate.entity, candidate.targetId)) return undefined;
  return buildRecordUrl(candidate.entity.trim().toLowerCase(), candidate.targetId);
}

/**
 * The record number as a link that opens the record in a NEW tab (owner 2026-12-04: "the number should be linked to
 * open the record which should open in another tab"). Click and key events stop here, so following the link never
 * selects, confirms or undoes the card it sits on.
 */
function RecordNumberLink({
  href,
  number,
  className,
}: {
  href: string;
  number: string;
  className: string;
}): React.ReactElement {
  return (
    <a
      className={className}
      href={href}
      target="_blank"
      rel="noopener noreferrer"
      title={`Open ${number} in a new tab`}
      onClick={e => e.stopPropagation()}
      onKeyDown={e => {
        // Only the keys the card acts on stop here; Escape and the rest still reach a host dialog.
        if (e.key === 'Enter' || e.key === ' ') e.stopPropagation();
      }}
    >
      {number}
    </a>
  );
}

// ── One 2-line candidate card (click to select; Confirm shows under the selection) ──
export function CandidateCard({
  candidate,
  selected,
  tone,
  showConfirm,
  compact = false,
  busy,
  readOnly,
  onSelect,
  onConfirm,
  onUndo,
  s,
}: {
  candidate: PrimaryCandidate;
  selected: boolean;
  /** `'primary'` → green auto-matched card; `'select'` → brand-blue when picked. */
  tone: 'select' | 'primary';
  showConfirm: boolean;
  /**
   * Reconcile variant (owner UAT 2026-08-14): the prototype's COMPACT single-row card
   * — `{name}` + `{type} · {n}% match` on the left, an always-visible inline "Confirm"
   * button on the right, no 72px floor. Default (`false`) keeps the email-form's taller
   * 2-line select-then-confirm card unchanged.
   */
  compact?: boolean;
  busy: boolean;
  readOnly: boolean;
  onSelect: () => void;
  onConfirm: () => void;
  /**
   * Reconcile variant (owner UAT 2026-08-19, item 2f): when THIS card is the current
   * primary (auto-matched 🟡 or confirmed 🟢, `tone === 'primary'`), its action button
   * is **Undo** instead of Confirm — clicking it un-files the association (back to
   * Confirm) while the other candidate cards keep their Confirm (switch) buttons.
   * Omitted ⇒ the primary card falls back to a Confirm button (default variant).
   */
  onUndo?: () => void;
  s: ConnectionsReviewStyles;
}): React.ReactElement {
  const selectedClass = tone === 'primary' ? s.cardPrimary : s.cardSelected;

  const { typeLabel: type, displayName, displayNumber, withheld, pending, showReason } = candidateDisplay(candidate);
  // The record link sits on the number, which only a record the reader can see carries.
  const numberHref = displayNumber ? candidateRecordHref(candidate) : undefined;
  const loading = pending ? (
    <Spinner size="extra-tiny" aria-label="Loading record name" data-testid="candidate-display-loading" />
  ) : null;
  const numberNode = (className: string): React.ReactNode =>
    displayNumber && numberHref ? (
      <RecordNumberLink href={numberHref} number={displayNumber} className={mergeClasses(className, s.recNumLink)} />
    ) : (
      <span className={className}>{displayNumber}</span>
    );

  // ── Compact (reconcile) — one row: meta on the left, inline Confirm on the right ──
  if (compact) {
    // The compact row has no reason line: a withheld card is titled by its match reason (its type is on the score line).
    const compactTitle = withheld ? (candidate.matchReason ?? type) : displayName;
    return (
      <div className={s.cardCell}>
        <div
          className={mergeClasses(s.candCompact, selected && selectedClass)}
          aria-label={`${displayNumber ? displayNumber + ' ' : ''}${compactTitle}`}
        >
          <div className={s.compactMeta} onClick={() => !readOnly && onSelect()}>
            <Text className={s.compactName} title={compactTitle}>
              {displayNumber ? (
                <>
                  {numberNode(s.compactNumber)} : {compactTitle}
                </>
              ) : (
                compactTitle
              )}
              {loading}
            </Text>
            <Text className={s.compactScore}>
              {type} · {pct(candidate.confidence)} match
            </Text>
          </div>
          {!readOnly ? (
            tone === 'primary' && onUndo ? (
              // Current primary (auto-matched/confirmed) → Undo un-files it (item 2f).
              <Button
                appearance="secondary"
                size="small"
                icon={<ArrowUndo16Regular />}
                disabled={busy}
                onClick={onUndo}
                data-testid="candidate-undo"
              >
                Undo
              </Button>
            ) : (
              // Non-primary candidate → Confirm switches the association to it.
              <Button
                appearance="primary"
                size="small"
                icon={<Checkmark16Filled />}
                disabled={busy}
                onClick={onConfirm}
              >
                Confirm
              </Button>
            )
          ) : null}
        </div>
      </div>
    );
  }

  // The radio is the identity text, not the whole card, so the record-number link is never inside it (a link nested in
  // a radio is hidden from or misread by screen readers; task 153 review). The card box stays the mouse target and
  // draws the focus ring while its radio has keyboard focus.
  return (
    <div className={s.cardCell}>
      <div className={mergeClasses(s.card, selected && selectedClass)} onClick={() => !readOnly && onSelect()}>
        <div className={s.cardHeadRow}>
          <Text className={s.cardIdentity}>
            {displayNumber ? numberNode(s.recNum) : null}
            <span
              role="radio"
              aria-checked={selected}
              aria-label={`${displayNumber ? displayNumber + ' ' : ''}${displayName}`}
              tabIndex={readOnly ? -1 : 0}
              className={s.cardRadio}
              onKeyDown={e => {
                if (readOnly) return;
                if (e.key === 'Enter' || e.key === ' ') {
                  e.preventDefault();
                  onSelect();
                }
              }}
            >
              {displayNumber ? (
                <span className={s.cardName}> : {displayName}</span>
              ) : (
                <span className={s.recNum}>{displayName}</span>
              )}
            </span>
            {loading}
          </Text>
          <span className={s.pctTag}>{pct(candidate.confidence)}</span>
        </div>
        {showReason ? <Text className={s.cardReason}>{candidate.matchReason}</Text> : null}
      </div>
      {showConfirm && !readOnly ? (
        <div className={s.confirmSlot}>
          <Button appearance="primary" size="small" icon={<Checkmark16Filled />} disabled={busy} onClick={onConfirm}>
            Confirm
          </Button>
        </div>
      ) : null}
    </div>
  );
}

// ── Blank slot — a candidate below the 70% floor (legitimately no match here) ──
export function BlankCard({ s }: { s: ConnectionsReviewStyles }): React.ReactElement {
  return (
    <div className={s.cardCell}>
      <div className={s.cardBlank} aria-hidden="true">
        No confident match
      </div>
    </div>
  );
}

// ── Confirmed primary — "{Type}: {number}" chip, clickable to open the record,
//    with a remove (×). Rendered in the merged "Related to" SECTION HEADER so the
//    confirmed association is visible while the section is collapsed. ──
export function ConfirmedChip({
  primary,
  busy,
  readOnly,
  onOpen,
  onRemove,
  s,
}: {
  primary: PrimaryCandidate;
  busy: boolean;
  readOnly: boolean;
  /** Open the associated record (omit → the value renders as plain text). */
  onOpen?: () => void;
  onRemove: () => void;
  s: ConnectionsReviewStyles;
}): React.ReactElement {
  // Prefer the denorm type label ("Matter") when the primary was filed via denorm
  // fields only (no typed `entity` to resolve); else map the typed entity; else the
  // generic fallback (owner UAT 2026-07-31 item 1). Feeds BOTH the chip and its tooltip.
  // A primary the reader's values are withheld for (or whose name is only an id) shows its type alone.
  const d = candidateDisplay(primary);
  const type = d.typeLabel;
  const name = !d.withheld && primary.targetName && !looksLikeGuid(primary.targetName) ? primary.targetName : undefined;
  const value = d.displayNumber ?? name;
  const title = [type, name, d.displayNumber].filter(Boolean).join(' · ');
  return (
    <div className={s.chipRow} data-testid="association-confirmed">
      <span className={s.chip} title={title}>
        <Text className={s.chipType}>{value ? `${type}:` : type}</Text>
        {!value ? null : onOpen ? (
          <button type="button" className={s.chipLink} onClick={onOpen} title={`Open ${title}`}>
            {value}
          </button>
        ) : (
          <Text className={s.chipValue}>{value}</Text>
        )}
        {!readOnly ? (
          <Tooltip content="Remove" relationship="label">
            <Button
              className={s.chipRemove}
              appearance="transparent"
              size="small"
              icon={<Dismiss12Regular />}
              aria-label="Remove"
              disabled={busy}
              onClick={onRemove}
            />
          </Tooltip>
        ) : null}
      </span>
    </div>
  );
}
