# Thin Theme-Aware Scrollbar (the Spaarke "modern grey scrollbar")

> **Last Reviewed**: 2026-11-30 (ADR-051 A1 — hidden until hover, solution-wide)
> **Status**: Current
> **Recurs often** — this is the canonical answer to "how do I get the thin grey scrollbar we use in the widgets / grids?"

## When

Any Spaarke surface where the browser's default (chunky, opaque) scrollbar looks wrong next to our Fluent v9 UI — dataset grids (Documents), the Email/Code Pages, widget scroll areas, modal scroll bodies, and OOB Dataverse form dialogs. Use this instead of re-inventing `::-webkit-scrollbar` rules inline (which drift).

## The one source of truth

**`src/client/shared/Spaarke.UI.Components/src/theme/scrollbar.ts`** — exported from `@spaarke/ui-components`:

| Export | Styles | Use when |
|---|---|---|
| `thinScrollbarStyle` | the element it is spread into | you have ONE known scroll container |
| `thinScrollbarDescendantStyle` | every scrollable descendant (`& *`) | you want blanket coverage from a surface / Code Page ROOT |

Both are Griffel `GriffelStyle` objects — spread into a `makeStyles` slot:

```ts
import { makeStyles } from '@fluentui/react-components';
import { thinScrollbarStyle, thinScrollbarDescendantStyle } from '@spaarke/ui-components';

const useStyles = makeStyles({
  // single scroller:
  scrollArea: { overflowY: 'auto', ...thinScrollbarStyle },
  // whole surface (Code Page root, dialog root):
  page: { height: '100%', overflow: 'hidden', ...thinScrollbarDescendantStyle },
});
```

The look — **hidden until hover** (ADR-051 A1, solution-wide): **8px** wide, **transparent** track; the thumb is **transparent at rest** and shows as **`colorNeutralStroke1`** (4px / `borderRadiusMedium`) while the scroller is hovered or has `:focus-within`, `Stroke1Hover` while the thumb itself is hovered. Only the colour changes, never the width, so the scrollbar's space stays reserved and content does not shift when the thumb appears. Firefox and Chromium/Edge 121+ use the standard `scrollbar-width:thin` + `scrollbar-color` (once either is set, Chromium ignores `::-webkit-scrollbar*` on that element); Safari and older Chromium use the `::-webkit-scrollbar*` pseudo-elements.

- **Keyboard:** `:focus-within` reveals the thumb when focus is inside the scroller. On touch devices there is no hover; mobile browsers draw their own overlay scrollbar while scrolling.
- **Lists too:** there is no always-visible variant. A lazy-scroll list's thumb appears as soon as the pointer is over it (owner decision, ADR-051 A1).
- **Mirrors** that cannot spread the canonical object — the Office add-ins' local `thinScrollbarStyle` (`AddFirmPanel.tsx`, `FindResultsList.tsx`) and `SpeAdminApp`'s global `useThinScrollbars` — copy the same values; change them in the same PR as `scrollbar.ts`.

## Why tokens, not hex (theme-awareness)

The thumb color is the semantic token `colorNeutralStroke1`, so it resolves to a light-gray thumb in light theme and a lighter-on-dark thumb in dark theme **automatically** via the active Fluent theme — no light/dark branching, no hardcoded hex (ADR-021). **This matters**: Code Pages like SmartTodo are dark-mode-capable (`resolveCodePageTheme`), so a hardcoded grey would look wrong in dark mode. Always use the token-based style, never a raw hex scrollbar.

## The gotcha: `::-webkit-scrollbar` does NOT cascade

Webkit scrollbar pseudo-elements style **only the element they are declared on** — they do not inherit to descendants. So `thinScrollbarStyle` on a wrapper does nothing for a nested scroller inside it. Two fixes:

1. Spread `thinScrollbarStyle` onto **each** actual `overflow:auto/scroll` element, OR
2. Spread `thinScrollbarDescendantStyle` (the `& *` variant) once at a **root** — covers every nested scroller (kanban columns, grids, dialogs), including ones added later. This is what the SmartTodo Code Page does (`SmartTodoApp.tsx` `page` slot).

## "What sets the length of the scroll indicator (thumb)?"

**The browser does — it is not settable via CSS for native scrollbars.** The thumb length is the ratio of the visible viewport to the total scrollable content: more content → shorter thumb; content barely overflowing → long thumb. `::-webkit-scrollbar-*` only controls **width/height, color, radius, track** — never thumb length. If you truly need a fixed-size or custom-length indicator you must replace the native scrollbar with a JS overlay scrollbar library (we do **not** — native + thin styling is the standard). So a "too-short" thumb is a signal the container has a lot of overflow, not a style bug.

## Non-React surfaces (OOB Dataverse form dialogs, raw index.html)

Where there is no Griffel (`makeStyles`) — e.g. an OOB `sprk_todo` form opened as a `navigateTo` modal, or a Code Page `index.html` global — inject the equivalent **raw CSS**. Mirror the same numbers so the look matches:

```css
/* hidden until hover (ADR-051 A1) — only the colour changes, the 8px width stays reserved */
* { scrollbar-width: thin; scrollbar-color: transparent transparent; }
*:hover, *:focus-within { scrollbar-color: #c7c7c7 transparent; }                /* light theme */
*::-webkit-scrollbar { width: 8px; height: 8px; }
*::-webkit-scrollbar-track { background: transparent; }
*::-webkit-scrollbar-thumb { background: transparent; border-radius: 4px; }
*:hover::-webkit-scrollbar-thumb, *:focus-within::-webkit-scrollbar-thumb { background: #c7c7c7; }
*:hover::-webkit-scrollbar-thumb:hover { background: #b0b0b0; }
/* dark theme: swap the thumb to a lighter-on-dark grey, e.g. #4a4a4a / #5a5a5a,
   gated on the surface theme — see oob-form-dialog-chrome.md for the injection
   mechanism (form OnLoad, cross-frame, theme-gated). */
```

**React code page `index.html`** (theme-aware, no hex at runtime): the Fluent tokens are CSS custom properties that `FluentProvider` defines on its own div, so they do not resolve on `#root` (its parent). Let the page scroll in the provider div instead — `#root` keeps `overflow: hidden`, and `#root > div` takes `overflow: auto` plus the rules above with `var(--colorNeutralStroke1, #d1d1d1)`, `var(--colorNeutralStroke1Hover, #c7c7c7)` and `var(--borderRadiusMedium, 4px)` (the fallbacks are the light-theme values). The 20 code pages whose `index.html` hid the `#root` scrollbar use this form (e.g. `src/solutions/ApExport/index.html`). `src/solutions/LegalWorkspace/index.html` uses the `*` form with the same `var()` values, which resolve for every scroller inside the provider; component styles (`thinScrollbarStyle`, or `scrollbarWidth: 'none'` with a reason) still win over these element-level rules.

For the OOB form-dialog case, inject this via the form OnLoad script per [`oob-form-dialog-chrome.md`](oob-form-dialog-chrome.md) — same cross-frame + theme-gating rules apply. The one live injection, `sprk_todo_hide_tabnav.js` (step 3), still injects the always-visible rules; moving it to the CSS above is a web-resource change with its own version bump and Dataverse deploy.

## Do NOT

- **Re-declare `::-webkit-scrollbar` inline** in a new `makeStyles` — spread the canonical object. (The `DataGrid.tsx` `gridScroll` inline copy that used `colorNeutralStroke2` / 4px was the last known drift; it was converged onto `thinScrollbarStyle` on 2026-08-31 — do not re-introduce a copy.)
- **Hardcode a hex thumb** on a theme-aware surface — it breaks in dark mode. Use the token-based style.
- **Spread `thinScrollbarStyle` on a wrapper and expect nested scrollers to thin** — they won't (no cascade); use the descendant variant or annotate the real scroller.
- **Try to set the thumb length** — it is native/proportional; not a CSS knob.
- **Hand-write a hover reveal** — the canonical style already is one. Removing a scrollbar entirely (`scrollbar-width: none`) needs a stated reason in a comment (e.g. a horizontal tab strip that scrolls by its own controls).

**Enforced by:** the `thin-scrollbar` rule in `src/client/shared/Spaarke.UI.Components/src/__tests__/themeGuards.test.ts`. In `@spaarke/ui-components`, a `makeStyles` slot with `overflow*: auto|scroll` must spread `thinScrollbarStyle` / `thinScrollbarDescendantStyle` or set `scrollbarWidth: 'none'`. The baseline is empty and capped at 0 (#3455), so a new slot cannot be listed instead of being fixed.

## Live examples

- Canonical: `src/client/shared/Spaarke.UI.Components/src/theme/scrollbar.ts`
- Code Page root (descendant variant): `src/solutions/SmartTodo/src/SmartTodoApp.tsx` (`page` slot)
- Single-scroller consumers: `DataGrid.tsx` `gridScroll` (canonical, converged 2026-08-31), `SprkModal.tsx`, `ConversationWorkspace` ThreadList, `KanbanBoard.tsx`, `CommunicationTimeline.tsx`
- Hidden on purpose (`scrollbarWidth: 'none'`, reason in a comment): `ModalScrollArea.tsx` (scrolls by its chevrons), the `WorkspaceShell.styles.ts` outer shell (sections carry their own scrollbars), `QuickActionChips.tsx` chip row, the `RichFilePreview.tsx` thumbnail cell (the iframe draws its own)

## Related

- [`infinite-scroll-list.md`](infinite-scroll-list.md) — the LIST half of the standard: infinite lazy-scroll (never a pager) paired with this scrollbar. Governed by [ADR-051](../../adr/ADR-051-infinite-scroll-lists.md).
- [`oob-form-dialog-chrome.md`](oob-form-dialog-chrome.md) — injecting CSS (incl. this scrollbar) into an OOB form dialog, cross-frame + theme-gated
- [`fluent-v9-theming.md`](fluent-v9-theming.md) — semantic tokens + dark-mode theme resolution
- [`modal-shell.md`](modal-shell.md) — `SprkModal`/`ModalScrollArea` (a `thinScrollbarStyle` consumer)
