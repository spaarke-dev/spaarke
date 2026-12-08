/**
 * Shared thin-scrollbar style fragment (spaarkeai-assistant-enhancements-r2
 * Phase 0 FIX 2; hide-until-hover since ADR-051 Amendment A1, 2026-11-30).
 *
 * Before this file, the "thin, light-gray, theme-aware" scrollbar look was
 * duplicated inline across several `makeStyles` blocks (ConversationView,
 * DataGrid, WorkspaceShell, SprkModal/ModalScrollArea) with small drifts
 * between copies (different stroke tokens, different border radii). This is
 * the ONE canonical definition — new call sites should spread this object
 * into a `makeStyles` slot rather than re-declaring the scrollbar rules.
 *
 * Usage (Griffel/`makeStyles` allows spreading plain style objects):
 * ```ts
 * const useStyles = makeStyles({
 *   scrollArea: {
 *     overflowY: 'auto',
 *     ...thinScrollbarStyle,
 *   },
 * });
 * ```
 *
 * Behaviour — hidden until hover (ADR-051 A1): an 8px scrollbar with a
 * transparent track whose thumb is transparent at rest and shows as
 * `colorNeutralStroke1` while the scroller is hovered (`:hover`) or holds
 * keyboard focus (`:focus-within`); `Stroke1Hover` while the thumb itself is
 * hovered (WebKit path). Only the colour changes, never the width, so the
 * scrollbar's space stays reserved and content does not shift when it appears.
 *
 * Semantic tokens only (ADR-021) — `colorNeutralStroke1` / `Stroke1Hover`
 * resolve to a light-gray thumb in light theme and an appropriate
 * (lighter-on-dark) thumb in dark theme automatically via the active Fluent
 * theme; no hardcoded hex, no light/dark branching needed here.
 *
 * `scrollbarWidth`/`scrollbarColor` (the standard properties) cover Firefox and
 * Chromium/Edge 121+ — once either is set, Chromium ignores the
 * `::-webkit-scrollbar*` rules on that element. The `::-webkit-scrollbar*`
 * pseudo-elements cover Safari and older Chromium. Track is transparent in both.
 */
import { tokens, type GriffelStyle } from '@fluentui/react-components';

/** Revealed thumb colour + transparent track, for the standard `scrollbar-color`. */
const REVEALED_SCROLLBAR_COLOR = `${tokens.colorNeutralStroke1} transparent`;

export const thinScrollbarStyle: GriffelStyle = {
  scrollbarWidth: 'thin',
  scrollbarColor: 'transparent transparent',
  '::-webkit-scrollbar': { width: '8px', height: '8px' },
  '::-webkit-scrollbar-track': { backgroundColor: 'transparent' },
  '::-webkit-scrollbar-thumb': {
    backgroundColor: 'transparent',
    borderRadius: tokens.borderRadiusMedium,
  },
  ':hover': {
    scrollbarColor: REVEALED_SCROLLBAR_COLOR,
    '::-webkit-scrollbar-thumb': { backgroundColor: tokens.colorNeutralStroke1 },
    '::-webkit-scrollbar-thumb:hover': { backgroundColor: tokens.colorNeutralStroke1Hover },
  },
  ':focus-within': {
    scrollbarColor: REVEALED_SCROLLBAR_COLOR,
    '::-webkit-scrollbar-thumb': { backgroundColor: tokens.colorNeutralStroke1 },
  },
};

/**
 * Descendant variant of {@link thinScrollbarStyle}.
 *
 * `::-webkit-scrollbar` pseudo-elements do NOT cascade — they only style the
 * element they are declared on. So `thinScrollbarStyle` alone thins only the
 * one container it is spread into. Spread THIS object into an app / Code Page
 * ROOT slot instead to thin EVERY scrollable descendant (`& *`) in one place —
 * no need to find and annotate each nested scroll container (kanban columns,
 * dialogs, grids added later). Same behaviour (each scroller's thumb hidden
 * until that scroller is hovered or holds focus) and same semantic tokens.
 *
 * Prefer {@link thinScrollbarStyle} on a single known scroller; reach for this
 * only at a surface root where you want blanket coverage.
 *
 * Usage:
 * ```ts
 * const useStyles = makeStyles({
 *   page: { height: '100%', overflow: 'hidden', ...thinScrollbarDescendantStyle },
 * });
 * ```
 */
export const thinScrollbarDescendantStyle: GriffelStyle = {
  '& *': {
    scrollbarWidth: 'thin',
    scrollbarColor: 'transparent transparent',
  },
  '& *::-webkit-scrollbar': { width: '8px', height: '8px' },
  '& *::-webkit-scrollbar-track': { backgroundColor: 'transparent' },
  '& *::-webkit-scrollbar-thumb': {
    backgroundColor: 'transparent',
    borderRadius: tokens.borderRadiusMedium,
  },
  '& *:hover': { scrollbarColor: REVEALED_SCROLLBAR_COLOR },
  '& *:focus-within': { scrollbarColor: REVEALED_SCROLLBAR_COLOR },
  '& *:hover::-webkit-scrollbar-thumb': { backgroundColor: tokens.colorNeutralStroke1 },
  '& *:focus-within::-webkit-scrollbar-thumb': { backgroundColor: tokens.colorNeutralStroke1 },
  '& *:hover::-webkit-scrollbar-thumb:hover': { backgroundColor: tokens.colorNeutralStroke1Hover },
};
