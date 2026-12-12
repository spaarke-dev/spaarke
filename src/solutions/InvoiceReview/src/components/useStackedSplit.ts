/**
 * useStackedSplit: the up / down divider between the row details and the invoice document in the Invoice Review right pane
 * (owner 2026-11-30: "allow the divider between top and bottom to resize vertical").
 *
 * Page-local on purpose (ADR-012: promote at a second consumer): the shared `useTwoPanelLayout` sizes side-by-side panels in pixels and
 * persists a width; this pane needs a top share of a column whose height follows the window, so it keeps a ratio. The divider itself is the
 * shared `PanelSplitter` in its `orientation="horizontal"` mode.
 *
 * - Drag: the top share follows the pointer, kept so the top keeps `minTopPx` and the bottom keeps `minBottomPx`.
 * - Keys: ArrowUp / ArrowDown move 5 %, Home / End go to the limits, Enter and double-click reset to the default.
 * - The ratio persists per browser under `storageKey`; storage that throws (private window, blocked site data) only loses the memory.
 */
import * as React from 'react';

export const STACKED_SPLIT_DEFAULT = 0.5;
const KEY_STEP = 0.05;
/** Outer bounds for a share that cannot be checked against a height: neither panel is ever closed, and a stored value stays usable in any window. */
const FALLBACK_MIN = 0.1;
const FALLBACK_MAX = 0.9;

export interface StackedSplitOptions {
  storageKey: string;
  defaultRatio?: number;
  minTopPx?: number;
  minBottomPx?: number;
}

export interface StackedSplit {
  /** The top panel's share of the column, 0-1. */
  ratio: number;
  containerRef: React.RefObject<HTMLDivElement | null>;
  isDragging: boolean;
  splitterHandlers: {
    onMouseDown: (e: React.MouseEvent) => void;
    onKeyDown: (e: React.KeyboardEvent) => void;
    onDoubleClick: () => void;
  };
}

function readRatio(key: string, fallback: number): number {
  try {
    const raw = window.localStorage.getItem(key);
    const n = raw === null ? NaN : Number(raw);
    return Number.isFinite(n) && n > 0 && n < 1 ? Math.min(Math.max(n, FALLBACK_MIN), FALLBACK_MAX) : fallback;
  } catch {
    return fallback;
  }
}

function writeRatio(key: string, ratio: number): void {
  try {
    window.localStorage.setItem(key, String(Math.round(ratio * 1000) / 1000));
    // eslint-disable-next-line no-restricted-syntax -- storage unavailable (private window, blocked site data): the split still works, it is only not remembered
  } catch {
    // nothing to tell the user: losing the remembered split is not an error they can act on
  }
}


/**
 * Clamp a top share so both panels keep their minimum heights. A column too short for both minimums, or not measured yet, keeps the
 * requested share inside 10-90 %, so a share saved in a short window never leaves a sliver in a tall one.
 */
export function clampStackedRatio(ratio: number, heightPx: number, minTopPx: number, minBottomPx: number): number {
  if (!(heightPx > 0) || heightPx < minTopPx + minBottomPx) return Math.min(Math.max(ratio, FALLBACK_MIN), FALLBACK_MAX);
  const lo = Math.max(minTopPx / heightPx, FALLBACK_MIN);
  const hi = Math.min(1 - minBottomPx / heightPx, FALLBACK_MAX);
  return Math.min(Math.max(ratio, lo), hi);
}

export function useStackedSplit({ storageKey, defaultRatio = STACKED_SPLIT_DEFAULT, minTopPx = 120, minBottomPx = 160 }: StackedSplitOptions): StackedSplit {
  const containerRef = React.useRef<HTMLDivElement | null>(null);
  const [ratio, setRatio] = React.useState(() => readRatio(storageKey, defaultRatio));
  const [isDragging, setDragging] = React.useState(false);


  const apply = React.useCallback(
    (next: number) => {
      const clamped = clampStackedRatio(next, containerRef.current?.getBoundingClientRect().height ?? 0, minTopPx, minBottomPx);
      setRatio(clamped);
      writeRatio(storageKey, clamped);
    },
    [storageKey, minTopPx, minBottomPx]
  );

  React.useEffect(() => {
    if (!isDragging) return undefined;
    const move = (e: MouseEvent) => {
      const box = containerRef.current?.getBoundingClientRect();
      if (!box || box.height <= 0) return;
      apply((e.clientY - box.top) / box.height);
    };
    const up = () => setDragging(false);
    document.addEventListener('mousemove', move);
    document.addEventListener('mouseup', up);
    return () => {
      document.removeEventListener('mousemove', move);
      document.removeEventListener('mouseup', up);
      // Drag over (mouseup) or the page gone mid-drag: give the page its cursor and text selection back either way.
      document.body.style.cursor = '';
      document.body.style.userSelect = '';
    };
  }, [isDragging, apply]);

  const onMouseDown = React.useCallback((e: React.MouseEvent) => {
    e.preventDefault();
    setDragging(true);
    document.body.style.cursor = 'row-resize';
    document.body.style.userSelect = 'none';
  }, []);

  const onKeyDown = React.useCallback(
    (e: React.KeyboardEvent) => {
      let next: number | null = null;
      if (e.key === 'ArrowUp') next = ratio - KEY_STEP;
      else if (e.key === 'ArrowDown') next = ratio + KEY_STEP;
      else if (e.key === 'Home') next = 0;
      else if (e.key === 'End') next = 1;
      else if (e.key === 'Enter') next = defaultRatio;
      if (next === null) return;
      e.preventDefault();
      apply(next);
    },
    [ratio, defaultRatio, apply]
  );

  const onDoubleClick = React.useCallback(() => apply(defaultRatio), [apply, defaultRatio]);

  return { ratio, containerRef, isDragging, splitterHandlers: { onMouseDown, onKeyDown, onDoubleClick } };
}
