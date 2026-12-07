/**
 * AISummaryDialog — Fluent v9 Dialog presenting an AI-generated summary for a
 * single Updates Feed event (Block 3E).
 *
 * #3122 — the dialog frame (surface, title row, loading / error states, footer
 * row), the Analysis card and the suggested-action rows are the shared
 * `AISummaryDialogFrame` / `AISummaryAnalysisCard` / `AISuggestedActionsList`
 * from `@spaarke/ui-components`, which the to-do AI Summary dialog composes
 * too. What stays here: the feed-event result shape, the event-type label and
 * event title, the confidence pill, the "Add to To Do" footer button and the
 * feed-action icons.
 *
 * Layout:
 *   Title:    SparkleRegular icon  +  "AI Summary"  +  event-type label  +  dismiss button
 *   Content:
 *     • Loading state:  Spinner with "Analyzing…" label
 *     • Error state:    MessageBar with user-friendly text + Retry button
 *     • Result state:
 *         – Analysis card (subtle Card with AI-generated text + confidence pill)
 *         – Suggested Actions list (clickable items with type-specific icons)
 *   Actions:  "Add to To Do" button (flags the event via onAddToTodo)
 *
 * Design constraints:
 *   - ALL colours from Fluent UI v9 semantic tokens — zero hardcoded hex/rgb
 *   - makeStyles (Griffel) only for custom styles
 *   - Icon-only buttons MUST have aria-label
 *   - Supports light, dark, and high-contrast modes automatically via token system
 *   - Fluent v9 components only
 *   - @fluentui/react-icons only
 *
 * Wire-up:
 *   The consuming component (ActivityFeedList or ActivityFeed) owns a
 *   useAISummary() hook instance and passes the relevant props here.
 *   The dialog is purely presentational — all fetch logic lives in the hook.
 */

import * as React from 'react';
import { Button, Text, makeStyles, mergeClasses, tokens } from '@fluentui/react-components';
import {
  ArrowReplyRegular,
  TaskListSquareLtrRegular,
  FolderOpenRegular,
  DocumentCheckmarkRegular,
  CheckmarkCircleRegular,
} from '@fluentui/react-icons';
import type { FluentIcon } from '@fluentui/react-icons';
import {
  AISummaryDialogFrame,
  AISummaryAnalysisCard,
  AISuggestedActionsList,
  type IAISuggestedActionItem,
} from '@spaarke/ui-components';

// ---------------------------------------------------------------------------
// AI Summary types — inlined (previously imported from the unused
// useAISummary hook, removed during the auth v2 cleanup). The dialog itself
// stays so the wiring can be re-introduced later via a hook that consumes
// @spaarke/auth's authenticatedFetch.
// ---------------------------------------------------------------------------

/** A single suggested action item with its icon identifier */
export interface IAISuggestedAction {
  /** Display label */
  label: string;
  /** Action type key used by the dialog to dispatch the action */
  type: 'reply' | 'create-task' | 'open-matter' | 'review' | 'approve';
  /** Icon name from @fluentui/react-icons (as string key for lazy resolution) */
  iconKey: 'ArrowReplyRegular' | 'TaskListSquareRegular' | 'FolderOpenRegular' | 'DocumentCheckmarkRegular' | 'CheckmarkCircleRegular';
}

/** AI Summary result — mirrors the BFF IAiSummaryResponse shape */
export interface IAISummaryResult {
  /** AI-generated summary text */
  summary: string;
  /** Suggested actions relevant to the event type */
  suggestedActions: IAISuggestedAction[];
  /** Confidence score (0-1) from the AI model */
  confidence: number;
  /** Whether this result came from mock data (true) or the live BFF (false) */
  isMockData: boolean;
}

// ---------------------------------------------------------------------------
// Icon resolution
// ---------------------------------------------------------------------------

/**
 * Resolve a string icon key to the corresponding Fluent icon component.
 * Kept local to avoid dynamic imports — the set is small and known at compile time.
 */
function resolveIcon(iconKey: IAISuggestedAction['iconKey']): FluentIcon {
  switch (iconKey) {
    case 'ArrowReplyRegular':
      return ArrowReplyRegular;
    case 'TaskListSquareRegular':
      return TaskListSquareLtrRegular;
    case 'FolderOpenRegular':
      return FolderOpenRegular;
    case 'DocumentCheckmarkRegular':
      return DocumentCheckmarkRegular;
    case 'CheckmarkCircleRegular':
      return CheckmarkCircleRegular;
    default:
      return TaskListSquareLtrRegular;
  }
}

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

/** Analysis result body: card + actions list */
interface IResultBodyProps {
  result: IAISummaryResult;
  onActionClick: (actionType: IAISuggestedAction['type']) => void;
}

const ResultBody: React.FC<IResultBodyProps> = ({ result, onActionClick }) => {
  const actions = React.useMemo<IAISuggestedActionItem[]>(
    () =>
      result.suggestedActions.map(action => {
        const ActionIcon = resolveIcon(action.iconKey);
        return { id: action.type, label: action.label, icon: <ActionIcon aria-hidden="true" /> };
      }),
    [result.suggestedActions]
  );

  // The shared list hands back the action's id, which is its type.
  const handleActionClick = React.useCallback(
    (id: string) => {
      onActionClick(id as IAISuggestedAction['type']);
    },
    [onActionClick]
  );

  return (
    <>
      {/* Analysis card */}
      <AISummaryAnalysisCard text={result.summary} isMockData={result.isMockData}>
        <div>
          <ConfidencePill confidence={result.confidence} />
        </div>
      </AISummaryAnalysisCard>

      {/* Suggested actions */}
      <AISuggestedActionsList actions={actions} onActionClick={handleActionClick} />
    </>
  );
};

// ---------------------------------------------------------------------------
// Props
// ---------------------------------------------------------------------------

export interface IAISummaryDialogProps {
  /** Whether the dialog is open */
  isOpen: boolean;
  /** The event being summarised */
  eventId: string;
  /** Event type string (e.g. "email", "invoice") for labelling */
  eventType: string | undefined;
  /** Event subject/title shown in the dialog title area */
  eventTitle: string;
  /** AI Summary result from useAISummary hook */
  result: IAISummaryResult | null;
  /** True while fetching */
  isLoading: boolean;
  /** Error message from the hook */
  error: string | null;
  /** Close the dialog */
  onClose: () => void;
  /** Retry after error */
  onRetry: () => void;
  /**
   * Called when the user clicks "Add to To Do".
   * The parent should flag the event via Dataverse or FeedTodoSyncContext.
   */
  onAddToTodo?: (eventId: string) => void;
}

// ---------------------------------------------------------------------------
// Component
// ---------------------------------------------------------------------------

export const AISummaryDialog: React.FC<IAISummaryDialogProps> = ({
  isOpen,
  eventId,
  eventType,
  eventTitle,
  result,
  isLoading,
  error,
  onClose,
  onRetry,
  onAddToTodo,
}) => {
  // Handle suggested action clicks.
  // In R1 these are visual only — future tasks will wire real navigation.
  const handleActionClick = React.useCallback(
    (actionType: IAISuggestedAction['type']) => {
      // Placeholder: in future tasks, dispatch to Xrm navigation or BFF action.
      // For now, "create-task" and "open-matter" are no-ops with console info.
      if (process.env.NODE_ENV !== 'production') {
        // eslint-disable-next-line no-console
        console.info(`[AISummaryDialog] Suggested action clicked: ${actionType} for event ${eventId}`);
      }
    },
    [eventId]
  );

  const handleAddToTodo = React.useCallback(() => {
    if (onAddToTodo) {
      onAddToTodo(eventId);
    }
    onClose();
  }, [onAddToTodo, eventId, onClose]);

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
      footer={
        <Button
          appearance="primary"
          size="small"
          icon={<TaskListSquareLtrRegular aria-hidden="true" />}
          onClick={handleAddToTodo}
          disabled={isLoading}
          aria-label="Add this event to your To Do list"
        >
          Add to To Do
        </Button>
      }
    >
      {result && <ResultBody result={result} onActionClick={handleActionClick} />}
    </AISummaryDialogFrame>
  );
};

AISummaryDialog.displayName = 'AISummaryDialog';

// Default export enables React.lazy() dynamic import for bundle-size optimization (Task 033).
// Named export AISummaryDialog above is preserved for direct imports in tests.
export default AISummaryDialog;
