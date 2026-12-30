/**
 * AISummaryDialog — Fluent v9 Dialog presenting an AI-generated summary for a
 * single Updates Feed event (Block 3E).
 *
 * #3122 — the dialog frame (surface, title row, loading / error states) and the
 * Analysis card are the shared `AISummaryDialogFrame` / `AISummaryAnalysisCard`
 * from `@spaarke/ui-components`, which the to-do AI Summary dialog composes too.
 * What stays here: the feed-event result shape, the event-type label and event
 * title, the confidence pill and the suggested-action list.
 *
 * #3835 — wired up: `ActivityFeed` feeds this dialog from `useAISummary`
 * (POST /api/workspace/ai/summary). Nothing in the dialog is a control that does
 * nothing:
 *   - the BFF returns suggested actions as plain strings, so they are shown as a
 *     plain list, not buttons;
 *   - there is no "Add to To Do" button: the feed has no working flag-as-to-do
 *     path (FeedTodoSyncContext no longer tracks per-event flags, R3 FR-14).
 *
 * Layout:
 *   Title:    SparkleRegular icon  +  "AI Summary"  +  event-type label  +  dismiss button
 *   Content:
 *     • Loading state:  Spinner with "Analyzing…" label
 *     • Error state:    MessageBar with user-friendly text + Retry button
 *     • Result state:   Analysis card (text + confidence pill), Suggested actions list
 *
 * Design constraints:
 *   - ALL colours from Fluent UI v9 semantic tokens — zero hardcoded hex/rgb
 *   - makeStyles (Griffel) only for custom styles
 *   - Fluent v9 components only
 *
 * The dialog is purely presentational — all fetch logic lives in useAISummary.
 */

import * as React from 'react';
import { Text, makeStyles, mergeClasses, tokens } from '@fluentui/react-components';
import { AISummaryDialogFrame, AISummaryAnalysisCard } from '@spaarke/ui-components';
import type { IAISummaryResult } from '../../hooks/useAISummary';

export type { IAISummaryResult } from '../../hooks/useAISummary';

// ---------------------------------------------------------------------------
// Styles
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  confidencePill: {
    display: 'inline-flex',
    alignItems: 'center',
    borderRadius: tokens.borderRadiusMedium,
    paddingTop: '2px',
    paddingBottom: '2px',
    paddingLeft: tokens.spacingHorizontalXS,
    paddingRight: tokens.spacingHorizontalXS,
    backgroundColor: tokens.colorNeutralBackground4,
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightSemibold,
    lineHeight: tokens.lineHeightBase100,
    whiteSpace: 'nowrap',
    marginTop: tokens.spacingVerticalXS,
  },
  confidencePillHigh: {
    backgroundColor: tokens.colorPaletteGreenBackground2,
    color: tokens.colorPaletteGreenForeground1,
  },
  confidencePillMedium: {
    backgroundColor: tokens.colorPaletteYellowBackground2,
    color: tokens.colorNeutralForeground1,
  },
  suggestedActionsSection: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
  },
  suggestedActionsLabel: {
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground2,
  },
  suggestedActionsList: {
    margin: '0px',
    paddingLeft: tokens.spacingHorizontalL,
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXXS,
    color: tokens.colorNeutralForeground1,
    fontSize: tokens.fontSizeBase300,
    lineHeight: tokens.lineHeightBase300,
  },
});

// ---------------------------------------------------------------------------
// Sub-components
// ---------------------------------------------------------------------------

/** Confidence badge displayed beneath the AI-generated summary text */
interface IConfidencePillProps {
  confidence: number;
}

const ConfidencePill: React.FC<IConfidencePillProps> = ({ confidence }) => {
  const styles = useStyles();
  const pct = Math.round(confidence * 100);
  const isHigh = pct >= 85;
  const isMedium = pct >= 65 && pct < 85;

  return (
    <span
      className={mergeClasses(
        styles.confidencePill,
        isHigh && styles.confidencePillHigh,
        isMedium && styles.confidencePillMedium
      )}
      aria-label={`AI confidence: ${pct}%`}
    >
      {`${pct}% confidence`}
    </span>
  );
};

/** Analysis result body: card + suggested-action list (plain text, not controls). */
interface IResultBodyProps {
  result: IAISummaryResult;
}

const ResultBody: React.FC<IResultBodyProps> = ({ result }) => {
  const styles = useStyles();

  return (
    <>
      {/* Analysis card */}
      <AISummaryAnalysisCard text={result.summary} isMockData={false}>
        <div>
          {result.confidence !== null && <ConfidencePill confidence={result.confidence} />}
        </div>
      </AISummaryAnalysisCard>

      {/* Suggested actions — advice from the model, not something the dialog can do for the user */}
      {result.suggestedActions.length > 0 && (
        <div className={styles.suggestedActionsSection}>
          <Text size={200} className={styles.suggestedActionsLabel}>
            Suggested actions
          </Text>
          <ul className={styles.suggestedActionsList} aria-label="Suggested actions">
            {result.suggestedActions.map((action, index) => (
              <li key={`${index}:${action}`}>{action}</li>
            ))}
          </ul>
        </div>
      )}
    </>
  );
};

// ---------------------------------------------------------------------------
// Props
// ---------------------------------------------------------------------------

export interface IAISummaryDialogProps {
  /** Whether the dialog is open */
  isOpen: boolean;
  /** Event type string (e.g. "email", "invoice") for labelling */
  eventType: string | undefined;
  /** Event subject/title shown in the dialog title area */
  eventTitle: string;
  /** AI Summary result from the useAISummary hook */
  result: IAISummaryResult | null;
  /** True while fetching */
  isLoading: boolean;
  /** Error message from the hook */
  error: string | null;
  /** Close the dialog */
  onClose: () => void;
  /** Retry after error */
  onRetry: () => void;
}

// ---------------------------------------------------------------------------
// Component
// ---------------------------------------------------------------------------

export const AISummaryDialog: React.FC<IAISummaryDialogProps> = ({
  isOpen,
  eventType,
  eventTitle,
  result,
  isLoading,
  error,
  onClose,
  onRetry,
}) => {
  // Derive a human-readable event type label for screen readers
  const eventTypeLabel = React.useMemo(() => {
    const typeMap: Record<string, string> = {
      email: 'Email',
      document: 'Document',
      documentreview: 'Document Review',
      invoice: 'Invoice',
      task: 'Task',
      meeting: 'Meeting',
      analysis: 'Analysis',
      'financial-alert': 'Financial Alert',
      'status-change': 'Status Change',
    };
    return typeMap[(eventType ?? '').toLowerCase()] ?? 'Event';
  }, [eventType]);

  return (
    <AISummaryDialogFrame
      isOpen={isOpen}
      isLoading={isLoading}
      error={error}
      onClose={onClose}
      onRetry={onRetry}
      titleAddon={
        <Text size={200} style={{ color: tokens.colorNeutralForeground3 }} aria-label={`Event type: ${eventTypeLabel}`}>
          {eventTypeLabel}
        </Text>
      }
      beforeBody={
        /* Event title hint */
        eventTitle && (
          <Text
            size={200}
            style={{
              display: 'block',
              color: tokens.colorNeutralForeground3,
              overflow: 'hidden',
              textOverflow: 'ellipsis',
              whiteSpace: 'nowrap',
              marginBottom: tokens.spacingVerticalXS,
            }}
            title={eventTitle}
          >
            {eventTitle}
          </Text>
        )
      }
    >
      {result && <ResultBody result={result} />}
    </AISummaryDialogFrame>
  );
};

AISummaryDialog.displayName = 'AISummaryDialog';

// Default export enables React.lazy() dynamic import for bundle-size optimization (Task 033).
// Named export AISummaryDialog above is preserved for direct imports in tests.
export default AISummaryDialog;
