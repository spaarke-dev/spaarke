/**
 * TodoAISummaryDialog — AI Summary dialog for to-do items showing a
 * Priority x Effort scoring grid.
 *
 * R5 FR-01 / task 002 — hoisted host-agnostic from
 * `src/solutions/LegalWorkspace/src/components/SmartToDo/TodoAISummaryDialog.tsx`.
 * Cross-folder imports re-homed: the `todoScoringTypes` type import + re-export
 * now resolve from the package's `../../types/todoScoringTypes`. Sibling cards
 * (`./PriorityScoreCard`, `./EffortScoreCard`) stay folder-local.
 *
 * #3122 — the dialog frame (surface, title row, loading / error states, footer
 * row), the Analysis card and the suggested-action rows are the shared
 * `AISummaryDialogFrame` / `AISummaryAnalysisCard` / `AISuggestedActionsList`
 * from `@spaarke/ui-components`, which the LegalWorkspace activity-feed dialog
 * composes too. What stays here: the scoring grid, the to-do subtitle, the
 * footer Close button and the scoring-action icons.
 *
 * Layout:
 *   Title: SparkleRegular + "AI Summary" + subtitle + dismiss button
 *   Content: scoring grid (PriorityScoreCard | EffortScoreCard), analysis
 *     card, suggested-actions list
 *   Actions: Close button
 *
 * Design constraints:
 *   - ALL colours from Fluent UI v9 semantic tokens — zero hardcoded hex/rgb
 *   - Icon-only buttons MUST have aria-label
 *   - Fluent v9 components only; @fluentui/react-icons only
 *
 * Wire-up:
 *   The consuming component owns the scoring data hook and passes props. The
 *   dialog is purely presentational — all fetch logic lives in the host.
 */

import * as React from 'react';
import { Button, Text, makeStyles, tokens } from '@fluentui/react-components';
import {
  ArrowUpRegular,
  PersonSwapRegular,
  MoneyRegular,
  TaskListSquareLtrRegular,
  FolderOpenRegular,
} from '@fluentui/react-icons';
import type { FluentIcon } from '@fluentui/react-icons';
import {
  AISummaryDialogFrame,
  AISummaryAnalysisCard,
  AISuggestedActionsList,
  type IAISuggestedActionItem,
} from '@spaarke/ui-components';
import { PriorityScoreCard } from './PriorityScoreCard';
import { EffortScoreCard } from './EffortScoreCard';
import type {
  ITodoPriorityScore,
  ITodoEffortScore,
  ITodoScoringResult,
  ITodoScoringAction,
} from '../../types/todoScoringTypes';
export type {
  ITodoPriorityScore,
  ITodoEffortScore,
  ITodoScoringResult,
  ITodoScoringAction,
  ITodoScoringPriorityFactor,
  ITodoScoringMultiplier,
  ITodoScoringEventContext,
} from '../../types/todoScoringTypes';

// ---------------------------------------------------------------------------
// Icon resolution
// ---------------------------------------------------------------------------

/**
 * Resolve a string icon key to the corresponding Fluent icon component.
 * Kept local to avoid dynamic imports — the set is small and known at compile time.
 */
function resolveActionIcon(iconKey: ITodoScoringAction['icon']): FluentIcon {
  switch (iconKey) {
    case 'ArrowUpRegular':
      return ArrowUpRegular;
    case 'PersonSwapRegular':
      return PersonSwapRegular;
    case 'MoneyRegular':
      return MoneyRegular;
    case 'TaskListSquareRegular':
      return TaskListSquareLtrRegular;
    case 'FolderOpenRegular':
    default:
      return FolderOpenRegular;
  }
}

// ---------------------------------------------------------------------------
// Styles
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  // The to-do subtitle sits in the title row and truncates.
  titleSubtitle: {
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
    color: tokens.colorNeutralForeground3,
    minWidth: 0,
    flex: '1 1 0',
  },

  // ── Scoring grid: 2-column, stacks on narrow ──────────────────────────────
  scoringGrid: {
    display: 'grid',
    gridTemplateColumns: '1fr 1fr',
    gap: tokens.spacingHorizontalM,
    // Stack vertically on narrow dialog widths
    '@media (max-width: 480px)': {
      gridTemplateColumns: '1fr',
    },
  },
});

// ---------------------------------------------------------------------------
// Sub-components
// ---------------------------------------------------------------------------

/** Result body: scoring grid + analysis + suggested actions */
interface IResultBodyProps {
  result: ITodoScoringResult;
  onActionClick: (label: string) => void;
}

const ResultBody: React.FC<IResultBodyProps> = ({ result, onActionClick }) => {
  const styles = useStyles();

  // A scoring action has no id of its own: its label identifies it (and is its React key).
  const actions = React.useMemo<IAISuggestedActionItem[]>(
    () =>
      result.suggestedActions.map(action => {
        const ActionIcon = resolveActionIcon(action.icon);
        return { id: action.label, label: action.label, icon: <ActionIcon aria-hidden="true" /> };
      }),
    [result.suggestedActions]
  );

  return (
    <>
      {/* ── Scoring grid: Priority (left) + Effort (right) ── */}
      <div className={styles.scoringGrid}>
        <PriorityScoreCard priority={result.priority} isMockData={result.isMockData} />
        <EffortScoreCard effort={result.effort} isMockData={result.isMockData} />
      </div>

      {/* ── Analysis card ── */}
      <AISummaryAnalysisCard text={result.analysis} isMockData={result.isMockData} spacedNotice />

      {/* ── Suggested actions ── */}
      <AISuggestedActionsList actions={actions} onActionClick={onActionClick} />
    </>
  );
};

// ---------------------------------------------------------------------------
// Props
// ---------------------------------------------------------------------------

export interface ITodoAISummaryDialogProps {
  /** Whether the dialog is open */
  isOpen: boolean;
  /** Subject / title of the to-do event (shown beneath the dialog title) */
  eventTitle: string;
  /** Scoring result from useTodoScoring hook */
  result: ITodoScoringResult | null;
  /** True while fetching from BFF or simulated mock delay */
  isLoading: boolean;
  /** User-friendly error message from the hook */
  error: string | null;
  /** Close the dialog */
  onClose: () => void;
  /** Retry after error */
  onRetry: () => void;
}

// ---------------------------------------------------------------------------
// Component
// ---------------------------------------------------------------------------

export const TodoAISummaryDialog: React.FC<ITodoAISummaryDialogProps> = ({
  isOpen,
  eventTitle,
  result,
  isLoading,
  error,
  onClose,
  onRetry,
}) => {
  const styles = useStyles();

  // Handle suggested action clicks.
  // In R1 these are visual only — future tasks will wire real navigation.
  const handleActionClick = React.useCallback((label: string) => {
    if (process.env.NODE_ENV !== 'production') {
      // eslint-disable-next-line no-console
      console.info(`[TodoAISummaryDialog] Suggested action clicked: "${label}"`);
    }
  }, []);

  return (
    <AISummaryDialogFrame
      isOpen={isOpen}
      size="wide"
      isLoading={isLoading}
      error={error}
      onClose={onClose}
      onRetry={onRetry}
      titleAddon={
        eventTitle && (
          <Text size={200} className={styles.titleSubtitle} title={eventTitle}>
            {eventTitle}
          </Text>
        )
      }
      footer={
        <Button appearance="secondary" size="small" onClick={onClose} aria-label="Close AI Summary dialog">
          Close
        </Button>
      }
    >
      {result && <ResultBody result={result} onActionClick={handleActionClick} />}
    </AISummaryDialogFrame>
  );
};

TodoAISummaryDialog.displayName = 'TodoAISummaryDialog';

// Default export enables React.lazy() dynamic import for bundle-size optimization.
// Named export TodoAISummaryDialog above is preserved for direct imports in tests.
export default TodoAISummaryDialog;
