/**
 * HeaderToolbar — canonical shared toolbar for record-header surfaces.
 *
 * Renders an optional left-aligned title (ellipsis on overflow) plus a
 * right-aligned strip of icon-only Fluent v9 Buttons. Each button is
 * wrapped in a Tooltip (relationship="label") and may overlay a
 * CounterBadge when its `badge` value is a positive integer.
 *
 * FR-01 (record-header-and-notepad-r1) — this is the "one shared toolbar"
 * consumed by `RecordHeaderShell` (this project) and future record-header
 * PCFs. Do NOT extend this component with VisualHost-internal concerns
 * (drill-through, chart-def wiring) — those live in `CardChrome.tsx`
 * (VisualHost-internal per FR-VH-05).
 *
 * Standards:
 *  - ADR-012  Shared component library (context-agnostic; no PCF imports)
 *  - ADR-021  Fluent v9 semantic tokens only — zero hex / rgb / hsl literals
 *  - ADR-022  React 16/17 safe — no `use()`, no `useSyncExternalStore`,
 *             no `createRoot`, no React 18-exclusive concurrent APIs
 *
 * @see ../../../../projects/record-header-and-notepad-r1/spec.md#fr-01
 */

import * as React from 'react';
import { Button, CounterBadge, Tooltip, makeStyles, shorthands, tokens } from '@fluentui/react-components';
import { ChevronDown20Regular, ChevronRight20Regular, Sparkle20Regular } from '@fluentui/react-icons';

import type { IHeaderToolbarProps, IHeaderToolbarSlot } from './types';
import { AiSummaryPopover } from '../AiSummaryPopover/AiSummaryPopover';

// ---------------------------------------------------------------------------
// Styles — module scope per fluent-v9-component-authoring.md
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  root: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    width: '100%',
    minWidth: 0,
    minHeight: '24px',
    boxSizing: 'border-box',
    ...shorthands.gap(tokens.spacingHorizontalS),
    // Neutral surface + text so the toolbar inherits page theming and
    // adapts to light / dark / high-contrast via semantic tokens.
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
  },

  title: {
    // v1.0.4: match OOB Dataverse form section header typography verified via
    // Elements inspector (2026-07-03): 14px Segoe UI, #242424 foreground,
    // semibold, 4px vertical padding, contrast 15.52. Rendering via <h2>
    // additionally exposes correct role="heading" for screen readers.
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
    color: tokens.colorNeutralForeground1,
    fontSize: tokens.fontSizeBase300,
    lineHeight: tokens.lineHeightBase300,
    fontWeight: tokens.fontWeightSemibold,
    paddingTop: tokens.spacingVerticalXS,
    paddingBottom: tokens.spacingVerticalXS,
    marginTop: 0,
    marginBottom: 0,
    flexGrow: 1,
    minWidth: 0,
  },

  // Collapse mode (ebilling-r1 task 200): the title text sits inside a native
  // <button>, reset to look like the plain heading text so the collapsible and
  // the plain header read the same. Only rendered when `collapse` is supplied.
  collapseButton: {
    display: 'inline-flex',
    alignItems: 'center',
    maxWidth: '100%',
    minWidth: 0,
    ...shorthands.gap(tokens.spacingHorizontalXS),
    ...shorthands.padding(0),
    ...shorthands.border(0),
    ...shorthands.borderRadius(tokens.borderRadiusMedium),
    backgroundColor: 'transparent',
    color: 'inherit',
    font: 'inherit',
    textAlign: 'start',
    cursor: 'pointer',
    ':hover': {
      color: tokens.colorNeutralForeground1Hover,
    },
    ':focus-visible': {
      outlineWidth: tokens.strokeWidthThick,
      outlineStyle: 'solid',
      outlineColor: tokens.colorStrokeFocus2,
    },
  },

  collapseLabel: {
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
    minWidth: 0,
  },

  collapseChevron: {
    display: 'inline-flex',
    flexShrink: 0,
  },

  // Invisible spacer used when no title is provided, so the icon strip
  // still hugs the trailing edge of the toolbar (matches CardChrome behavior).
  titleSpacer: {
    flexGrow: 1,
    minWidth: 0,
  },

  iconSlots: {
    display: 'flex',
    alignItems: 'center',
    flexShrink: 0,
    // v1.0.18 UAT: `gap: spacingHorizontalS` (4px) between icons — bumped from
    // XS (2px) which was uncomfortably tight now that count badges are visible.
    // `paddingInlineEnd: spacingHorizontalM` (8px) insets the whole icon strip
    // from the trailing edge so the badges don't kiss the container edge.
    ...shorthands.gap(tokens.spacingHorizontalS),
    paddingInlineEnd: tokens.spacingHorizontalM,
  },

  // Positioned wrapper so CounterBadge can overlay the top-right corner
  // of its icon button without shifting layout. Fluent v9 badges use a
  // small filled treatment (color="brand"), so overlay honours theming.
  slotAnchor: {
    position: 'relative',
    display: 'inline-flex',
  },

  badge: {
    position: 'absolute',
    // v1.0.17 UAT: badge sits at the icon's upper-right CORNER (not over the
    // icon body). Small negative offsets nudge it slightly outward so the
    // circle overhangs the button edge — classic notification-badge look.
    // Paired with `size="small"` on CounterBadge (see JSX below) so the count
    // is legible without swallowing the underlying icon.
    top: '-4px',
    insetInlineEnd: '-4px',
    zIndex: 1,
    // Non-interactive — clicks pass through to the button behind it.
    pointerEvents: 'none',
  },
});

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

/**
 * FR-01: badge is rendered ONLY when the value is a positive integer.
 * `undefined`, `null`, `0`, negatives, and non-finite values suppress it.
 */
function shouldRenderBadge(value: number | undefined): value is number {
  return typeof value === 'number' && Number.isFinite(value) && value > 0;
}

// ---------------------------------------------------------------------------
// Component
// ---------------------------------------------------------------------------

/**
 * Canonical shared toolbar (FR-01). See file-level comment for the binding
 * rules. The component is a plain functional component to preserve React
 * 16/17 compatibility per ADR-022 (no React 18-exclusive APIs).
 */
export const HeaderToolbar: React.FC<IHeaderToolbarProps> = ({ title, iconSlots, aiSummary, collapse }) => {
  const styles = useStyles();
  const hasTitle = typeof title === 'string' && title.trim().length > 0;

  return (
    <div className={styles.root} data-testid="header-toolbar">
      {collapse ? (
        // Collapse mode: heading semantics kept, the title becomes the toggle.
        // A native <button> gives click, Enter and Space for free. Without a
        // title the button still renders (chevron only) so a collapsed body can
        // always be reopened.
        <h2 className={styles.title} data-testid="header-toolbar-title">
          <button
            type="button"
            className={styles.collapseButton}
            aria-expanded={!collapse.collapsed}
            aria-controls={collapse.controlsId}
            aria-label={hasTitle ? undefined : 'Show or hide section'}
            title={hasTitle ? title : undefined}
            onClick={collapse.onToggle}
            data-testid="header-toolbar-collapse"
          >
            <span className={styles.collapseChevron} aria-hidden={true}>
              {collapse.collapsed ? <ChevronRight20Regular /> : <ChevronDown20Regular />}
            </span>
            {hasTitle ? <span className={styles.collapseLabel}>{title}</span> : null}
          </button>
        </h2>
      ) : hasTitle ? (
        // v1.0.4: render as <h2> so screen readers announce it with role="heading"
        // (matches OOB form section header semantics). Fluent v9 <Text> renders
        // a <span> with role="generic" which is functionally correct but doesn't
        // match the OOB accessibility contract the user cited.
        <h2 className={styles.title} title={title} aria-label={title} data-testid="header-toolbar-title">
          {title}
        </h2>
      ) : (
        // Spacer keeps icons right-aligned when no title is provided.
        <span aria-hidden={true} className={styles.titleSpacer} />
      )}

      <div className={styles.iconSlots} data-testid="header-toolbar-icons">
        {aiSummary ? (
          <AiSummaryPopover
            trigger={
              <Tooltip content="AI Summary" relationship="label">
                <Button appearance="subtle" size="small" icon={<Sparkle20Regular />} aria-label="View AI summary" />
              </Tooltip>
            }
            onFetchSummary={aiSummary.onFetchSummary}
            emptyText={aiSummary.emptyText}
            positioning="below"
          />
        ) : null}
        {iconSlots.map((slot: IHeaderToolbarSlot) => {
          const showBadge = shouldRenderBadge(slot.badge);

          return (
            // Tooltip with relationship="label" wires aria-label to the
            // icon-only Button per Fluent v9 accessibility guidance.
            <Tooltip
              key={slot.key}
              content={slot.tooltip}
              relationship="label"
              // Skip Fluent's default show-delay for snappier hover on
              // dense toolbars — matches VisualHost CardChrome UX.
              withArrow={false}
            >
              <span className={styles.slotAnchor} data-testid={`header-toolbar-slot-${slot.key}`}>
                <Button
                  appearance="subtle"
                  size="small"
                  icon={slot.icon}
                  onClick={slot.onClick}
                  disabled={slot.disabled === true}
                  // Additive (ebilling-r1 task 200): only an explicit `disabledFocusable: true`
                  // adds the prop, so a slot without it renders exactly as before.
                  {...(slot.disabledFocusable === true ? { disabledFocusable: true } : {})}
                  aria-label={slot.tooltip}
                  data-testid={`header-toolbar-button-${slot.key}`}
                  ref={slot.buttonRef}
                />
                {showBadge ? (
                  <CounterBadge
                    className={styles.badge}
                    count={slot.badge as number}
                    color="brand"
                    // v1.0.17 UAT: keep size "small" — the earlier "medium"
                    // bump made the badge cover the icon face. Real-Xrm count
                    // fix (v1.0.16, useRelatedCount client-side entities.length)
                    // is what made the badge visible in the first place; size
                    // was never actually the reason it looked hidden.
                    size="small"
                    appearance="filled"
                    data-testid={`header-toolbar-badge-${slot.key}`}
                  />
                ) : null}
              </span>
            </Tooltip>
          );
        })}
      </div>
    </div>
  );
};
