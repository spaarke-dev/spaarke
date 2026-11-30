/**
 * PanelSplitter Component
 *
 * A draggable, keyboard-accessible vertical splitter between resizable panels.
 * Renders a 4px grip area with hover/focus indicators and an ARIA role="separator"
 * for accessibility compliance.
 *
 * Features:
 * - Mouse drag to resize
 * - Keyboard resize (ArrowLeft / ArrowRight)
 * - Double-click to reset to default split
 * - ARIA separator role with aria-valuenow
 * - Fluent v9 design tokens for all styling (ADR-021)
 *
 * @see ADR-021 - Fluent UI v9 design system
 * @see ADR-012 - Shared component library
 */

import * as React from 'react';
import { makeStyles, mergeClasses, tokens } from '@fluentui/react-components';

// ---------------------------------------------------------------------------
// Props
// ---------------------------------------------------------------------------

export interface PanelSplitterProps {
  /** Mouse down handler — start drag operation */
  onMouseDown: (e: React.MouseEvent) => void;
  /** Key down handler — keyboard resize */
  onKeyDown: (e: React.KeyboardEvent) => void;
  /** Double-click handler — reset to default split */
  onDoubleClick: () => void;
  /** Whether the splitter is actively being dragged */
  isDragging: boolean;
  /** Current split ratio (0-1) for ARIA aria-valuenow (left, or top, panel proportion) */
  currentRatio: number;
  /**
   * Which way the divider runs. `'vertical'` (default) sits between side-by-side panels and drags left / right;
   * `'horizontal'` sits between stacked panels and drags up / down (the caller's handlers decide the keys).
   */
  orientation?: 'vertical' | 'horizontal';
  /** Accessible name (default "Resize panels"). */
  ariaLabel?: string;
}

// ---------------------------------------------------------------------------
// Styles
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  splitter: {
    width: '4px',
    cursor: 'col-resize',
    backgroundColor: tokens.colorNeutralStroke1,
    transitionProperty: 'background-color',
    transitionDuration: '150ms',
    transitionTimingFunction: 'ease',
    position: 'relative',
    flexShrink: 0,
    // Focus ring via outline
    outlineStyle: 'none',
    ':hover': {
      backgroundColor: tokens.colorBrandBackground,
    },
    ':focus-visible': {
      backgroundColor: tokens.colorBrandBackground,
      outlineWidth: '2px',
      outlineStyle: 'solid',
      outlineColor: tokens.colorStrokeFocus2,
      outlineOffset: '-2px',
    },
  },
  // Stacked panels: a full-width 4px bar dragged up / down.
  horizontal: {
    width: 'auto',
    height: '4px',
    cursor: 'row-resize',
  },
  splitterDragging: {
    backgroundColor: tokens.colorBrandBackgroundPressed,
  },
  // Visual grip dots indicator (centered in the splitter)
  grip: {
    position: 'absolute',
    top: '50%',
    left: '50%',
    transform: 'translate(-50%, -50%)',
    display: 'flex',
    flexDirection: 'column',
    gap: '3px',
    pointerEvents: 'none',
  },
  gripRow: {
    flexDirection: 'row',
  },
  gripDot: {
    width: '3px',
    height: '3px',
    borderRadius: tokens.borderRadiusCircular,
    backgroundColor: tokens.colorNeutralForeground3,
  },
});

// ---------------------------------------------------------------------------
// Component
// ---------------------------------------------------------------------------

export function PanelSplitter({
  onMouseDown,
  onKeyDown,
  onDoubleClick,
  isDragging,
  currentRatio,
  orientation = 'vertical',
  ariaLabel = 'Resize panels',
}: PanelSplitterProps): React.JSX.Element {
  const styles = useStyles();
  const isHorizontal = orientation === 'horizontal';

  // Convert ratio (0-1) to integer percentage for ARIA
  const valueNow = Math.round(currentRatio * 100);

  return (
    <div
      className={mergeClasses(
        styles.splitter,
        isHorizontal && styles.horizontal,
        isDragging && styles.splitterDragging
      )}
      role="separator"
      aria-orientation={orientation}
      aria-valuenow={valueNow}
      aria-valuemin={0}
      aria-valuemax={100}
      aria-label={ariaLabel}
      tabIndex={0}
      onMouseDown={onMouseDown}
      onKeyDown={onKeyDown}
      onDoubleClick={onDoubleClick}
    >
      {/* Visual grip indicator — three dots */}
      <div className={mergeClasses(styles.grip, isHorizontal && styles.gripRow)}>
        <div className={styles.gripDot} />
        <div className={styles.gripDot} />
        <div className={styles.gripDot} />
      </div>
    </div>
  );
}
