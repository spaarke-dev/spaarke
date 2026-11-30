/**
 * Shared thin-scrollbar style fragment (spaarkeai-assistant-enhancements-r2
 * Phase 0 FIX 2).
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
 * Semantic tokens only (ADR-021) — `colorNeutralStroke1` / `Stroke1Hover`
 * resolve to a light-gray thumb in light theme and an appropriate
 * (lighter-on-dark) thumb in dark theme automatically via the active Fluent
 * theme; no hardcoded hex, no light/dark branching needed here.
 *
 * `scrollbarWidth`/`scrollbarColor` (the standard properties) cover Firefox and
 * Chromium/Edge 121+ — once either is set, Chromium ignores the
 * `::-webkit-scrollbar*` rules on that element. The `::-webkit-scrollbar*`
 * pseudo-elements cover Safari and older Chromium. Track is transparent in both.
 *
 * Variant: {@link autoHideScrollbarStyle} — same look, thumb hidden until the
 * scroller is hovered or holds focus (ADR-051 approved alternative).
 */
import { tokens, type GriffelStyle } from '@fluentui/react-components';

export const thinScrollbarStyle: GriffelStyle = {
  scrollbarWidth: 'thin',
  scrollbarColor: `${tokens.colorNeutralStroke1} transparent`,
  '::-webkit-scrollbar': { width: '8px', height: '8px' },
  '::-webkit-scrollbar-track': { backgroundColor: 'transparent' },
  '::-webkit-scrollbar-thumb': {
    backgroundColor: tokens.colorNeutralStroke1,
    borderRadius: tokens.borderRadiusMedium,
  },
  '::-webkit-scrollbar-thumb:hover': { backgroundColor: tokens.colorNeutralStroke1Hover },
};

/**
 * "Hidden until hover" variant of {@link thinScrollbarStyle} — the ADR-051
 * approved alternative for calm, content-first panes.
 *
 * Same thin, token-based scrollbar (8px, transparent track,
 * `colorNeutralStroke1` thumb, `Stroke1Hover` on thumb hover), but the thumb is
 * transparent until the scroller is hovered (`:hover`) or holds keyboard focus
 * (`:focus-within`). The scrollbar keeps its width while hidden — only its
 * colour changes — so content never shifts when the thumb appears.
 *
 * Use on ONE known scroller, like `thinScrollbarStyle` (`::-webkit-scrollbar`
 * does not cascade; there is no descendant variant of this style). Do not use
 * it where the scrollbar is the only sign that more content exists (a list
 * whose last visible row looks complete) — use `thinScrollbarStyle` there.
 *
 * Semantic tokens only (ADR-021): the revealed thumb resolves per theme, so
 * dark mode needs no branching.
 *
 * Usage:
 * ```ts
 * const useStyles = makeStyles({
 *   pane: { overflowY: 'auto', ...autoHideScrollbarStyle },
 * });
 * ```
 */
export const autoHideScrollbarStyle: GriffelStyle = {
  scrollbarWidth: 'thin',
  scrollbarColor: 'transparent transparent',
  '::-webkit-scrollbar': { width: '8px', height: '8px' },
  '::-webkit-scrollbar-track': { backgroundColor: 'transparent' },
  '::-webkit-scrollbar-thumb': {
    backgroundColor: 'transparent',
    borderRadius: tokens.borderRadiusMedium,
  },
  ':hover': {
    scrollbarColor: `${tokens.colorNeutralStroke1} transparent`,
    '::-webkit-scrollbar-thumb': { backgroundColor: tokens.colorNeutralStroke1 },
    '::-webkit-scrollbar-thumb:hover': { backgroundColor: tokens.colorNeutralStroke1Hover },
  },
  ':focus-within': {
    scrollbarColor: `${tokens.colorNeutralStroke1} transparent`,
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
 * dialogs, grids added later). Same semantic tokens, so it stays theme-aware
 * (light-gray thumb in light theme, lighter-on-dark in dark theme) with no
 * hardcoded hex.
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
    scrollbarColor: `${tokens.colorNeutralStroke1} transparent`,
  },
  '& *::-webkit-scrollbar': { width: '8px', height: '8px' },
  '& *::-webkit-scrollbar-track': { backgroundColor: 'transparent' },
  '& *::-webkit-scrollbar-thumb': {
    backgroundColor: tokens.colorNeutralStroke1,
    borderRadius: tokens.borderRadiusMedium,
  },
  '& *::-webkit-scrollbar-thumb:hover': { backgroundColor: tokens.colorNeutralStroke1Hover },
};
