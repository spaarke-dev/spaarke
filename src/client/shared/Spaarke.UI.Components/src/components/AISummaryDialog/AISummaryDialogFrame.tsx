/**
 * AISummaryDialogFrame — the one frame behind the two "AI Summary" dialogs (#3122): the to-do dialog
 * (`TodoAISummaryDialog` in `@spaarke/smart-todo-components`) and the activity-feed dialog
 * (`AISummaryDialog` in LegalWorkspace). Each used to carry its own copy of this presentation.
 *
 * The frame owns what both dialogs share and nothing that differs:
 *   - the Fluent Dialog surface, the title row (sparkle icon + "AI Summary") and the header dismiss button;
 *   - the loading state ("Analyzing…"), the error state (message + Retry) and the slot for the result;
 *   - the footer row.
 * `AISummaryAnalysisCard` (the "Analysis" card) and `AISuggestedActionsList` (the suggested-action rows)
 * are the two result pieces both dialogs render.
 *
 * What stays in each dialog: its data and result shape, the title add-on (to-do subtitle / event-type
 * label), any content above the body, the footer buttons, and what a suggested action does.
 *
 * Presentation only — no fetch, no Xrm. Fluent v9 semantic tokens only (ADR-021). React 16/17-safe (no
 * React 18 APIs), because the package is consumed by PCFs as well as React 19 Code Pages.
 *
 * Main barrel only: not exported from `pcf-safe`.
 */

import * as React from 'react';
import {
  Dialog,
  DialogSurface,
  DialogBody,
  DialogTitle,
  DialogContent,
  DialogActions,
  Button,
  Spinner,
  Card,
  CardHeader,
  Text,
  MessageBar,
  MessageBarBody,
  MessageBarActions,
  makeStyles,
  mergeClasses,
  shorthands,
  tokens,
} from '@fluentui/react-components';
import { SparkleRegular, DismissRegular } from '@fluentui/react-icons';

// ---------------------------------------------------------------------------
// Styles
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  // ── Dialog surface ─────────────────────────────────────────────────────────
  surfaceNarrow: {
    maxWidth: '480px',
    width: '90vw',
  },
  surfaceWide: {
    maxWidth: '640px',
    width: '92vw',
  },

  // ── Title row ─────────────────────────────────────────────────────────────
  titleRow: {
    display: 'flex',
    flexDirection: 'row',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
    flex: '1 1 0',
  },
  // The wide frame hosts a title add-on that truncates, so the row may shrink below its content.
  titleRowWide: {
    minWidth: 0,
  },
  titleIcon: {
    color: tokens.colorBrandForeground1,
    fontSize: '20px',
    flexShrink: 0,
  },
  titleText: {
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
  },
  titleTextWide: {
    flexShrink: 0,
  },

  // ── Content area ──────────────────────────────────────────────────────────
  contentArea: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
  },
  contentAreaNarrow: {
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    minHeight: '120px',
  },
  contentAreaWide: {
    paddingTop: tokens.spacingVerticalXS,
    paddingBottom: tokens.spacingVerticalXS,
  },

  // ── Loading state ─────────────────────────────────────────────────────────
  loadingContainer: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    gap: tokens.spacingVerticalS,
  },
  loadingNarrow: {
    paddingTop: tokens.spacingVerticalXL,
    paddingBottom: tokens.spacingVerticalXL,
  },
  loadingWide: {
    paddingTop: tokens.spacingVerticalXXL,
    paddingBottom: tokens.spacingVerticalXXL,
    minHeight: '200px',
  },

  // ── Footer actions row ────────────────────────────────────────────────────
  footerDivider: {
    borderTopWidth: '1px',
    borderTopStyle: 'solid',
    borderTopColor: tokens.colorNeutralStroke2,
    paddingTop: tokens.spacingVerticalS,
    display: 'flex',
    justifyContent: 'flex-end',
  },

  // ── Analysis card ─────────────────────────────────────────────────────────
  analysisCard: {
    backgroundColor: tokens.colorNeutralBackground2,
    ...shorthands.borderColor(tokens.colorNeutralStroke2),
  },
  analysisCardHeader: {
    paddingBottom: tokens.spacingVerticalXS,
  },
  analysisText: {
    color: tokens.colorNeutralForeground1,
    lineHeight: tokens.lineHeightBase400,
  },
  mockDataNotice: {
    color: tokens.colorNeutralForeground4,
    fontStyle: 'italic',
  },
  mockDataNoticeSpaced: {
    display: 'block',
    marginTop: tokens.spacingVerticalXS,
  },

  // ── Suggested actions section ─────────────────────────────────────────────
  suggestedActionsSection: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
  },
  suggestedActionsLabel: {
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground2,
  },
  actionsList: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXXS,
    paddingLeft: '0px',
    margin: '0px',
    listStyleType: 'none',
  },
  actionItem: {
    display: 'flex',
    flexDirection: 'row',
    alignItems: 'center',
  },
  actionButton: {
    justifyContent: 'flex-start',
    paddingLeft: tokens.spacingHorizontalS,
    paddingRight: tokens.spacingHorizontalS,
    color: tokens.colorBrandForeground1,
    ':hover': {
      backgroundColor: tokens.colorNeutralBackground2Hover,
      color: tokens.colorBrandForeground2,
    },
  },
});

// ---------------------------------------------------------------------------
// Frame
// ---------------------------------------------------------------------------

/**
 * `narrow` (480px) is the compact feed dialog; `wide` (640px) is the to-do dialog, whose body carries the
 * two scoring cards side by side and whose title add-on truncates.
 */
export type AISummaryDialogSize = 'narrow' | 'wide';

export interface IAISummaryDialogFrameProps {
  /** Whether the dialog is open. */
  isOpen: boolean;
  /** Close the dialog (header dismiss button and Fluent's own close paths). */
  onClose: () => void;
  /** Retry after an error. */
  onRetry: () => void;
  /** True while the summary is being fetched: shows the busy indicator and hides everything else in the body. */
  isLoading: boolean;
  /** User-friendly error message; shown (with Retry) when not loading. */
  error: string | null;
  /** Surface width and spacing preset. Default `narrow`. */
  size?: AISummaryDialogSize;
  /** Rendered in the title row, after "AI Summary". */
  titleAddon?: React.ReactNode;
  /** Rendered inside the dialog content, above the body area (always shown). */
  beforeBody?: React.ReactNode;
  /** Footer row content (the dialog's own buttons). Omit it and the footer row is not rendered. */
  footer?: React.ReactNode;
  /** The result body. Rendered only when not loading and there is no error. */
  children?: React.ReactNode;
}

export const AISummaryDialogFrame: React.FC<IAISummaryDialogFrameProps> = ({
  isOpen,
  onClose,
  onRetry,
  isLoading,
  error,
  size = 'narrow',
  titleAddon,
  beforeBody,
  footer,
  children,
}) => {
  const styles = useStyles();
  const wide = size === 'wide';

  return (
    <Dialog
      open={isOpen}
      onOpenChange={(_event, data) => {
        if (!data.open) {
          onClose();
        }
      }}
    >
      <DialogSurface className={wide ? styles.surfaceWide : styles.surfaceNarrow}>
        <DialogBody>
          {/* ── Title ─────────────────────────────────────────────────── */}
          <DialogTitle
            action={
              <Button
                appearance="subtle"
                aria-label="Close AI Summary dialog"
                size="small"
                icon={<DismissRegular aria-hidden="true" />}
                onClick={onClose}
              />
            }
          >
            <div className={mergeClasses(styles.titleRow, wide && styles.titleRowWide)}>
              <SparkleRegular className={styles.titleIcon} aria-hidden="true" />
              <Text size={400} className={mergeClasses(styles.titleText, wide && styles.titleTextWide)}>
                AI Summary
              </Text>
              {titleAddon}
            </div>
          </DialogTitle>

          {/* ── Content ───────────────────────────────────────────────── */}
          <DialogContent>
            {beforeBody}

            <div className={mergeClasses(styles.contentArea, wide ? styles.contentAreaWide : styles.contentAreaNarrow)}>
              {/* Loading state */}
              {isLoading && (
                <div
                  className={mergeClasses(styles.loadingContainer, wide ? styles.loadingWide : styles.loadingNarrow)}
                  aria-live="polite"
                  aria-busy="true"
                >
                  <Spinner size="medium" />
                  <Text size={200} style={{ color: tokens.colorNeutralForeground3 }}>
                    Analyzing…
                  </Text>
                </div>
              )}

              {/* Error state */}
              {!isLoading && error && (
                <MessageBar intent="error" layout="multiline">
                  <MessageBarBody>
                    <Text size={200}>{error}</Text>
                  </MessageBarBody>
                  <MessageBarActions
                    containerAction={
                      <Button appearance="transparent" size="small" onClick={onRetry}>
                        Retry
                      </Button>
                    }
                  />
                </MessageBar>
              )}

              {/* Result state */}
              {!isLoading && !error && children}
            </div>
          </DialogContent>

          {/* ── Actions ───────────────────────────────────────────────── */}
          {footer != null && (
            <DialogActions>
              <div className={styles.footerDivider}>{footer}</div>
            </DialogActions>
          )}
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
};

AISummaryDialogFrame.displayName = 'AISummaryDialogFrame';

// ---------------------------------------------------------------------------
// Analysis card
// ---------------------------------------------------------------------------

export interface IAISummaryAnalysisCardProps {
  /** The AI-generated analysis text. */
  text: string;
  /** Rendered between the text and the preview notice (e.g. a confidence pill). */
  children?: React.ReactNode;
  /** Whether the result is preview data: shows the "Preview data" notice. */
  isMockData: boolean;
  /** Put the preview notice on its own line with a small top margin (the wide to-do dialog). */
  spacedNotice?: boolean;
}

export const AISummaryAnalysisCard: React.FC<IAISummaryAnalysisCardProps> = ({
  text,
  children,
  isMockData,
  spacedNotice = false,
}) => {
  const styles = useStyles();

  return (
    <Card appearance="subtle" className={styles.analysisCard}>
      <CardHeader
        className={styles.analysisCardHeader}
        header={
          <Text size={200} weight="semibold" style={{ color: tokens.colorNeutralForeground2 }}>
            Analysis
          </Text>
        }
      />
      <Text size={300} className={styles.analysisText}>
        {text}
      </Text>
      {children}
      {isMockData && (
        <Text size={100} className={mergeClasses(styles.mockDataNotice, spacedNotice && styles.mockDataNoticeSpaced)}>
          Preview data — connect to BFF for live AI analysis
        </Text>
      )}
    </Card>
  );
};

AISummaryAnalysisCard.displayName = 'AISummaryAnalysisCard';

// ---------------------------------------------------------------------------
// Suggested actions
// ---------------------------------------------------------------------------

export interface IAISuggestedActionItem {
  /** Stable id: the React key, and the value handed back to `onActionClick`. */
  id: string;
  /** Button label. */
  label: string;
  /**
   * Leading icon element, e.g. <ArrowUpRegular aria-hidden="true" />. An element, not a Fluent icon component, so a
   * host whose own @fluentui/react-icons install differs from this package's still type-checks.
   */
  icon: React.ReactElement;
}

export interface IAISuggestedActionsListProps {
  actions: readonly IAISuggestedActionItem[];
  /** Called with the clicked action's `id`. */
  onActionClick: (id: string) => void;
}

interface ISuggestedActionRowProps {
  action: IAISuggestedActionItem;
  onActionClick: (id: string) => void;
}

const SuggestedActionRow: React.FC<ISuggestedActionRowProps> = React.memo(({ action, onActionClick }) => {
  const styles = useStyles();
  const handleClick = React.useCallback(() => {
    onActionClick(action.id);
  }, [onActionClick, action.id]);

  return (
    <li className={styles.actionItem}>
      <Button appearance="subtle" size="small" icon={action.icon} className={styles.actionButton} onClick={handleClick}>
        {action.label}
      </Button>
    </li>
  );
});

SuggestedActionRow.displayName = 'SuggestedActionRow';

/** The "Suggested actions" label and list. Renders nothing when there are no actions. */
export const AISuggestedActionsList: React.FC<IAISuggestedActionsListProps> = ({ actions, onActionClick }) => {
  const styles = useStyles();

  if (actions.length === 0) {
    return null;
  }

  return (
    <div className={styles.suggestedActionsSection}>
      <Text size={200} className={styles.suggestedActionsLabel}>
        Suggested actions
      </Text>
      <ul className={styles.actionsList} role="list" aria-label="Suggested actions">
        {actions.map(action => (
          <SuggestedActionRow key={action.id} action={action} onActionClick={onActionClick} />
        ))}
      </ul>
    </div>
  );
};

AISuggestedActionsList.displayName = 'AISuggestedActionsList';
