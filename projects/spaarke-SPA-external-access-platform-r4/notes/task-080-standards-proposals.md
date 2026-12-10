# Task 080: standards proposals (FR-34)

Drafted 2026-11-30 from shipped code; owner decisions below. All three are Path C cases from spec §ADR Tensions. They add documented cases and change no ADR rule, so no amendment is needed.

Each proposal is an additive edit inside an existing section; nothing is renumbered or restructured. Owner-approved edits are applied by the main session (`.claude/` is main-session only, root CLAUDE.md §3).

---

## (a) The record-action icon map as repo guidance

**Target:** `docs/standards/MODAL-DESIGN-SYSTEM.md` §9 "Do / Don't": one new table row.

**Why there:** that file is where developers read how to build a record modal, and the record toolbar sits in the modal header. A new `.claude/patterns/ui/` pointer would be a second place to look for a single rule.

**Exact text** (new row at the end of the §9 table):

```markdown
| Give record-level actions their icon from `RECORD_ACTION_ICONS` (20Regular, keyed by action id; `@spaarke/ui-components/components/RecordCommandBar`) and render them with `RecordCommandBar` | Pick a Fluent icon per surface for Refresh, Upload, Delete, History and the other record actions, or add a map entry without a reviewed change |
```

**Code evidence:**
- `src/client/shared/Spaarke.UI.Components/src/components/RecordCommandBar/recordActionIcons.ts` holds `RECORD_ACTION_ICONS`, a frozen constant with 20 entries. FR-05's twelve are refresh, upload, newMessage, addTask, addEvent, submitInvoice, copyLink, expandSection, download, delete, history and send. Later reviewed additions:
  - edit and changeStatus (R4 015);
  - reset (R4 032);
  - decide, accept, disallow, add and clearSelection (ebilling DEF-074).

  The type `RecordActionIconId` is `keyof typeof RECORD_ACTION_ICONS`.
- Consumers: the external SPA's `components/record/RecordTemplateModal.tsx` (`RECORD_ACTION_ICONS[actionId]`) and `record/sections/MessagesSection.tsx`. ebilling's InvoiceReview command bar (#3394) also uses it, so it already has more than one consumer.

**Enforcement:**
- **Type:** `recordTemplate.types.ts` keys the SPA's toolbar action ids to `RecordActionIconId`, so a config cannot name an icon outside the map.
- **Test:** `RecordCommandBar/__tests__/RecordCommandBar.test.tsx` `iconMap_HoldsExactlyTheFr05EntriesPlusTheDef074Five` pins the map, so adding an entry fails the test until the change is reviewed.
- **Prose, for other surfaces:** a lint rule cannot tell a "record action" icon from any other icon.

---

## (b) Child dialogs mount inside the parent SprkModal

**Target:** `docs/standards/MODAL-DESIGN-SYSTEM.md` §5 "Dismiss semantics": one paragraph after the table's closing sentence.

**Exact text:**

```markdown
**Child dialogs.** A dialog opened from inside a `SprkModal` (an upload, a new message, a confirm, a version list) is a `SprkModal` preset rendered as a React descendant of the parent modal, not beside it. That keeps one chrome family, so the nested-modal warning in `MODAL-DECISION-CRITERIA.md` (different families) does not apply. Focus is trapped in the child while it is open. Esc follows the child's own `dismiss`: a `light` child (browse, preview) closes on Esc and leaves the parent open; an `explicit` or `alert` child (`FormModal`, `ConfirmModal`) ignores Esc, so neither the child nor the parent closes and a draft is kept. When the child closes, focus returns to the control that opened it, or to the parent dialog when that control is gone or sat in a portalled menu. Cancel stays in `footerStart`.
```

**Code evidence:**
- `src/client/external-spa/src/components/createAction.tsx`: `useChildDialog`, `currentFocusTarget` and `restoreFocusTo`. A menu item resolves to its open menu button (D-50, #3397).
- `src/client/external-spa/tests/RecordTemplateChildDialogs.test.tsx` (task 004, D-50):
  - Tab wraps inside the child, with an untrapped control case;
  - the child is a React descendant of its section, with a sibling control case;
  - Esc in a `FormModal` or `ConfirmModal` leaves both open with the typed value kept;
  - Cancel returns focus to the opener, and a later Esc closes the record;
  - Esc closes Version history (a `light` child) first;
  - the D-50 must-fire and must-not-fire focus cases.
- Owner decision 2026-11-11 (project CLAUDE.md §3): Esc in a form or confirm child closes neither dialog.

**Enforcement:**
- **Test** for the SPA: `RecordTemplateChildDialogs.test.tsx`.
- **Prose** repo-wide: whether a dialog is rendered inside or beside its parent is a JSX-tree fact that a lint rule cannot check across components.

---

## (c) The Xrm-free surface case in record-modal-selection

**Target:** `.claude/patterns/ui/record-modal-selection.md`, "Key Rules": one bullet after the Layout 2 bullet.

**Exact text:**

```markdown
- **No Xrm (external SPA, any surface outside Dataverse)** — Layout 1 is not available; a record opens in `SprkModal` size `lg` (Layout 2 family) with the record template's own content. Do NOT emulate `navigateTo` or iframe a Dataverse form. Reference: `src/client/external-spa/src/components/record/RecordTemplateModal.tsx`.
```

**Code evidence:** in `RecordTemplateModal.tsx` (~`:656–660`), every external record type opens in `<SprkModal … size="lg">`. Child records use `components/record/ChildRecordModal.tsx`. The SPA has no Xrm: it runs on Azure Static Web Apps.

**Enforcement:** prose. Whether a host has Xrm is a runtime fact about the surface, not something a type or lint rule can see. The existing "do NOT iframe-embed `main.aspx`" rule already covers the main misuse.

---

## Owner decisions

| Proposal | Decision | Date |
|---|---|---|
| (a) icon map row in MODAL-DESIGN-SYSTEM §9 | Approved as drafted ("Approve all three"); applied | 2026-11-30 |
| (b) child-dialog paragraph in MODAL-DESIGN-SYSTEM §5 | Approved as drafted; applied, plus a one-line reference to `useChildDialog` and its test | 2026-11-30 |
| (c) Xrm-free bullet in record-modal-selection Key Rules | Approved as drafted; applied, with "Last Reviewed" updated | 2026-11-30 |

## Edits for the main session (after approval)

1. `docs/standards/MODAL-DESIGN-SYSTEM.md` §9: add the (a) row.
2. `docs/standards/MODAL-DESIGN-SYSTEM.md` §5: add the (b) paragraph.
3. `.claude/patterns/ui/record-modal-selection.md` Key Rules: add the (c) bullet and update its "Last Reviewed" line.

The file footer of `MODAL-DESIGN-SYSTEM.md` asks for a `.claude/CHANGELOG.md` row only when a size number, the header/footer contract or a preset changes. None of these does.
