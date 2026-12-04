/**
 * R4 task 048 (FR-32, #2466): the phone layout at a viewport of 480px or less.
 *
 * jsdom has no layout and does not evaluate media queries, so the CSS contract is proven the way
 * RecordTemplateModal.test.tsx proves the 1000px stack: an element carries exactly the atomic classes a phone rule
 * compiles to (Griffel class names hash the property, value AND media query, so the class proves the 480px breakpoint).
 * The overflow decision is JS, so `window.matchMedia` is stubbed to answer the phone query either way.
 *
 * What runs for real: `RecordTemplateModal` (with the shared `RecordCommandBar` and `SprkModal`), `PortalWorkspaceShell`,
 * `TabStrip`, `phoneLayout`. Substituted: the caller's `/me` read (`getExternalUserContext`), and the record read (a
 * `seed` row with a `readRecord` stand-in). The 375px browser check (no horizontal scroll, every control 44px or more) is
 * recorded in notes/task-048-notes.md and repeated on dev by task 058.
 */
import * as React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen, within } from '@testing-library/react';
import {
  Accordion,
  AccordionHeader,
  AccordionItem,
  AccordionPanel,
  Button,
  Dropdown,
  FluentProvider,
  Link,
  Option,
  SpinButton,
  Tab,
  TabList,
  Table,
  TableHeader,
  TableHeaderCell,
  TableRow,
  ToggleButton,
  makeStyles,
  tokens,
  webLightTheme,
  buttonClassNames,
} from '@fluentui/react-components';
import { DocumentRegular } from '@fluentui/react-icons';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

const h = vi.hoisted(() => ({ getExternalUserContext: vi.fn() }));

vi.mock('../src/auth/bff-client', async () => {
  const actual = await vi.importActual<typeof import('../src/auth/bff-client')>('../src/auth/bff-client');
  return { ...actual, getExternalUserContext: h.getExternalUserContext };
});

import {
  CUSTOM_BUTTON_SELECTOR,
  PHONE_MAX_WIDTH_PX,
  PHONE_MEDIA,
  PHONE_MEDIA_QUERY,
  PHONE_TOUCH_TARGET_CSS,
  TOUCH_TARGET,
  useIsPhoneWidth,
} from '../src/components/phoneLayout';
import { createDOMRenderer, makeStaticStyles as coreMakeStaticStyles } from '@griffel/core';
import { AppHeader, PARTNER_PORTAL_TITLE } from '../src/components/AppHeader';
import { RecordDetailFields, type RecordDetailEntity } from '../src/components/detail/RecordDetailFields';
import { PHONE_OVERFLOW_ACTIONS, RECORD_TEMPLATES } from '../src/components/record/recordTemplates';
import { RECORD_SECTION_LABELS, type RecordSectionId } from '../src/components/record/recordTemplate.types';
import { RecordTemplateModal } from '../src/components/record/RecordTemplateModal';
import { PortalWorkspaceShell } from '../src/components/shell/PortalWorkspaceShell';
import { TabStrip } from '../src/components/shell/TabStrip';

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

/** Stubs `window.matchMedia` so the phone query answers `phone`; other queries answer false. */
function stubViewport(phone: boolean): { setPhone: (next: boolean) => void } {
  const listeners = new Set<() => void>();
  let matches = phone;
  vi.stubGlobal(
    'matchMedia',
    vi.fn((query: string) => ({
      get matches() {
        return query === PHONE_MEDIA_QUERY ? matches : false;
      },
      media: query,
      onchange: null,
      addEventListener: (_: string, cb: () => void) => listeners.add(cb),
      removeEventListener: (_: string, cb: () => void) => listeners.delete(cb),
      addListener: () => undefined,
      removeListener: () => undefined,
      dispatchEvent: () => false,
    }))
  );
  return {
    setPhone: next => {
      matches = next;
      listeners.forEach(cb => cb());
    },
  };
}

/** The atomic classes a style object compiles to (the RecordTemplateModal.test.tsx probe). */
function atomicClassesOf(style: Parameters<typeof makeStyles>[0][string]): string[] {
  const useProbe = makeStyles({ probe: style });
  let classes = '';
  const Probe: React.FC = () => {
    classes = useProbe().probe;
    return null;
  };
  const { unmount } = render(<Probe />);
  unmount();
  return classes.split(/\s+/).filter(c => c && !c.startsWith('___'));
}

function expectPhoneRule(el: Element, rule: Parameters<typeof makeStyles>[0][string]): void {
  const classes = atomicClassesOf({ [PHONE_MEDIA]: rule });
  expect(classes.length).toBeGreaterThan(0);
  for (const c of classes) expect(el.classList.contains(c)).toBe(true);
}

const guid = (n: number): string => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;

const standInSection = (id: RecordSectionId): React.ReactNode => (
  <section aria-label={RECORD_SECTION_LABELS[id]} data-testid={`record-section-${id}`} />
);

/** A document record (toolbar: Refresh, Download, Copy link). Copy link always shows; Download needs a file host. */
async function openDocument(): Promise<HTMLElement> {
  const seed = {
    sprk_documentid: guid(301),
    sprk_documentname: 'Engagement letter.pdf',
  };
  render(
    <FluentProvider theme={webLightTheme}>
      <RecordTemplateModal
        open
        onClose={() => undefined}
        config={RECORD_TEMPLATES.sprk_document}
        recordIds={[guid(301)]}
        index={0}
        onIndexChange={() => undefined}
        seed={seed}
        readRecord={async () => seed}
        renderSection={standInSection}
      />
    </FluentProvider>
  );
  const dialog = await screen.findByRole('dialog');
  await within(dialog).findByTestId('record-command-bar');
  return dialog;
}

beforeEach(() => {
  h.getExternalUserContext.mockReset();
  h.getExternalUserContext.mockResolvedValue({ contactId: guid(7), email: 'me@example.test', projects: [] });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

// ---------------------------------------------------------------------------
// The breakpoint
// ---------------------------------------------------------------------------

describe('phone breakpoint (FR-32)', () => {
  it('is one 480px constant, used by both the media key and the matchMedia query', () => {
    expect(PHONE_MAX_WIDTH_PX).toBe(480);
    expect(PHONE_MEDIA_QUERY).toBe('(max-width: 480px)');
    expect(PHONE_MEDIA).toBe('@media (max-width: 480px)');
    expect(TOUCH_TARGET).toBe('44px');
  });

  it('the touch-target rule applies only inside the phone query and covers buttons, menu items, tabs and inputs', () => {
    expect(PHONE_TOUCH_TARGET_CSS.trim().startsWith('@media (max-width: 480px) {')).toBe(true);
    for (const cls of [
      'fui-Button',
      'fui-ToggleButton',
      'fui-MenuItem',
      'fui-Tab',
      'fui-Input',
      'fui-Select__select',
    ]) {
      expect(PHONE_TOUCH_TARGET_CSS).toContain(`.${cls}.${cls}`);
    }
    expect(PHONE_TOUCH_TARGET_CSS).toContain(`.${buttonClassNames.root}`);
    expect(PHONE_TOUCH_TARGET_CSS).toContain('min-height: 44px');
    expect(PHONE_TOUCH_TARGET_CSS).toContain('min-width: 44px');
  });

  // Griffel's `makeStaticStyles` hook is a no-op when NODE_ENV is 'test', so the rule cannot be observed by rendering the
  // hook. These two tests cover it instead: the CSS compiles through Griffel into a real stylesheet, and the source pins
  // prove the hook is built from that CSS and mounted by the app shell.
  it('the touch-target CSS compiles through Griffel into a stylesheet rule inside the phone query', () => {
    const renderer = createDOMRenderer(document);
    const stylesBefore = document.querySelectorAll('style').length;
    coreMakeStaticStyles(PHONE_TOUCH_TARGET_CSS)({ renderer });
    const inserted = [...document.querySelectorAll('style')].slice(stylesBefore);
    const cssText = inserted
      .flatMap(el => [...((el as HTMLStyleElement).sheet?.cssRules ?? [])].map(rule => rule.cssText))
      .join('\n');
    expect(cssText).toMatch(/@media \(max-width: 480px\)/);
    expect(cssText).toContain(`.${buttonClassNames.root}.${buttonClassNames.root}`);
    expect(cssText).toMatch(/min-height:\s*44px/);
    inserted.forEach(el => el.remove());
  });

  it('the hook is built from that CSS and the app shell mounts it (source pins)', () => {
    const layout = readFileSync(resolve(__dirname, '..', 'src/components/phoneLayout.ts'), 'utf8');
    expect(layout).toMatch(/export const usePhoneTouchTargetStyles = makeStaticStyles\(TOUCH_TARGET_CSS\);/);
    expect(layout).toMatch(/export const PHONE_TOUCH_TARGET_CSS = TOUCH_TARGET_CSS;/);
    const app = readFileSync(resolve(__dirname, '..', 'src/App.tsx'), 'utf8');
    expect(app).toMatch(/import\s*\{\s*usePhoneTouchTargetStyles\s*\}\s*from\s*'\.\/components\/phoneLayout'/);
    const shell = app.slice(app.indexOf('const AppShell'));
    expect(shell).toMatch(/^\s*usePhoneTouchTargetStyles\(\);/m);
  });

  // D-49 (#3370): the SPA's own native buttons (a record section's open row or title, a field link) were 36-40px high
  // at 375px because the rule above listed only Fluent classes.
  it('D-49: the rule also gives custom native buttons (no fui- class) 44 x 44px, inside the phone query', () => {
    expect(CUSTOM_BUTTON_SELECTOR).toBe('button:not([class*="fui-"])');
    const block = PHONE_TOUCH_TARGET_CSS.slice(PHONE_TOUCH_TARGET_CSS.indexOf('{') + 1);
    const firstRule = block.slice(0, block.indexOf('}'));
    expect(firstRule).toContain(CUSTOM_BUTTON_SELECTOR);
    expect(firstRule).toContain('min-height: 44px');
    expect(firstRule).toContain('min-width: 44px');

    const renderer = createDOMRenderer(document);
    const stylesBefore = document.querySelectorAll('style').length;
    coreMakeStaticStyles(PHONE_TOUCH_TARGET_CSS)({ renderer });
    const inserted = [...document.querySelectorAll('style')].slice(stylesBefore);
    const cssText = inserted
      .flatMap(el => [...((el as HTMLStyleElement).sheet?.cssRules ?? [])].map(rule => rule.cssText))
      .join('\n');
    expect(cssText).toContain('button:not([class*="fui-"])');
    inserted.forEach(el => el.remove());
  });

  it('D-49 must fire: a record field link (a custom native button) matches the custom-button selector', () => {
    const cfg = {
      entity: 'sprk_event',
      label: 'Event',
      idAttribute: 'sprk_eventid',
      titleAttributes: ['sprk_name'],
      fields: [
        {
          attribute: 'sprk_regarding',
          label: 'Regarding',
          link: () => ({ entity: 'sprk_matter', id: guid(41), noun: 'matter' }),
        },
      ],
    } as unknown as RecordDetailEntity;
    render(
      <FluentProvider theme={webLightTheme}>
        <RecordDetailFields cfg={cfg} record={{ sprk_regarding: 'Matter M' }} onOpenLink={() => undefined} />
      </FluentProvider>
    );
    const link = screen.getByRole('button', { name: /^Open matter/ });
    expect(link.className).not.toMatch(/fui-/);
    expect(link.matches(CUSTOM_BUTTON_SELECTOR)).toBe(true);
    // The 44px link stays level with its label: the rows align on the first baseline at phone width only.
    const list = screen.getByTestId('record-detail-fields');
    expectPhoneRule(list, { alignItems: 'baseline' });
    expect(atomicClassesOf({ alignItems: 'baseline' }).some(c => list.classList.contains(c))).toBe(false);
  });

  it('D-49 must not fire: no button Fluent renders matches the custom-button selector (their fui- class rules size them)', () => {
    render(
      <FluentProvider theme={webLightTheme}>
        <Button>Fluent</Button>
        <ToggleButton>Toggle</ToggleButton>
        <TabList defaultSelectedValue="a">
          <Tab value="a">Tab A</Tab>
        </TabList>
        <Accordion>
          <AccordionItem value="1">
            <AccordionHeader>Accordion header</AccordionHeader>
            <AccordionPanel>panel</AccordionPanel>
          </AccordionItem>
        </Accordion>
        <Link as="button">Link button</Link>
        <Dropdown aria-label="Dropdown" clearable defaultValue="One" defaultSelectedOptions={['One']}>
          <Option>One</Option>
        </Dropdown>
        <SpinButton aria-label="Spin" defaultValue={1} />
        <Table aria-label="Table" sortable>
          <TableHeader>
            <TableRow>
              <TableHeaderCell sortDirection="ascending">Name</TableHeaderCell>
            </TableRow>
          </TableHeader>
        </Table>
      </FluentProvider>
    );
    const buttons = Array.from(document.body.querySelectorAll('button'));
    // Every kind rendered at least one native button, so the check is not vacuous.
    expect(buttons.length).toBeGreaterThanOrEqual(9);
    const caught = buttons.filter(b => b.matches(CUSTOM_BUTTON_SELECTOR)).map(b => b.outerHTML.slice(0, 120));
    expect(caught).toEqual([]);
    expect(screen.getByRole('button', { name: 'Fluent' }).classList.contains(buttonClassNames.root)).toBe(true);
  });

  it('useIsPhoneWidth follows the viewport', () => {
    const viewport = stubViewport(false);
    let seen: boolean[] = [];
    const Probe: React.FC = () => {
      seen = [...seen, useIsPhoneWidth()];
      return null;
    };
    render(<Probe />);
    expect(seen.at(-1)).toBe(false);
    act(() => viewport.setPhone(true));
    expect(seen.at(-1)).toBe(true);
    act(() => viewport.setPhone(false));
    expect(seen.at(-1)).toBe(false);
  });
});

// ---------------------------------------------------------------------------
// The record toolbar: secondary actions in the shared bar's overflow
// ---------------------------------------------------------------------------

describe('record toolbar at phone width (FR-32)', () => {
  it('lists only secondary actions for the overflow, never Refresh or a type primary', () => {
    expect([...PHONE_OVERFLOW_ACTIONS].sort()).toEqual(['changeStatus', 'copyLink', 'delete', 'history']);
    for (const primary of ['refresh', 'download', 'submitInvoice', 'edit'] as const) {
      expect(PHONE_OVERFLOW_ACTIONS.has(primary)).toBe(false);
    }
  });

  it('at 480px or less, Copy link moves into "More actions" with tooltip = aria-label; Refresh stays inline', async () => {
    stubViewport(true);
    const dialog = await openDocument();
    const bar = within(dialog).getByTestId('record-command-bar');
    expect(within(bar).getByRole('button', { name: 'Refresh' })).toBeTruthy();
    expect(within(bar).queryByRole('button', { name: 'Copy link' })).toBeNull();

    fireEvent.click(within(bar).getByRole('button', { name: 'More actions' }));
    const item = await screen.findByTestId('record-command-bar-item-copyLink');
    expect(item.getAttribute('aria-label')).toBe('Copy link');
    expect(item.textContent).toContain('Copy link');
  });

  it('negative: wider than 480px, every action stays inline and there is no "More actions"', async () => {
    stubViewport(false);
    const dialog = await openDocument();
    const bar = within(dialog).getByTestId('record-command-bar');
    expect(within(bar).getByRole('button', { name: 'Refresh' })).toBeTruthy();
    expect(within(bar).getByRole('button', { name: 'Copy link' })).toBeTruthy();
    expect(within(bar).queryByRole('button', { name: 'More actions' })).toBeNull();
  });

  it('the record content and header facts carry the phone rules (one column, tighter padding)', async () => {
    stubViewport(true);
    const dialog = await openDocument();
    // The scrolling content element is the columns' grandparent (content > ready > columns).
    const scroller = within(dialog).getByTestId('record-template-columns').parentElement!.parentElement!;
    expectPhoneRule(scroller, { paddingBlock: tokens.spacingVerticalM, paddingInline: tokens.spacingHorizontalS });
    const facts = within(dialog).getByTestId('record-template-header').querySelector('dl')!;
    expectPhoneRule(facts, { flexDirection: 'column', width: '100%' });
  });
});

// ---------------------------------------------------------------------------
// The shell and the tab strip
// ---------------------------------------------------------------------------

function renderShell(assistantCollapsed: boolean): ReturnType<typeof render> {
  return render(
    <FluentProvider theme={webLightTheme}>
      <PortalWorkspaceShell
        widgetTabs={[{ id: 'docs', title: 'My Documents', icon: DocumentRegular }]}
        activeTabId="docs"
        onSelectTab={() => undefined}
        onCloseTab={() => undefined}
        onAddWidget={() => undefined}
        assistant={<p>assistant body</p>}
        renderWidget={id => <p>widget {id}</p>}
        assistantCollapsed={assistantCollapsed}
        onToggleAssistant={() => undefined}
        assistantDock="right"
        onMoveAssistant={() => undefined}
      />
    </FluentProvider>
  );
}

describe('workspace shell at phone width (FR-32)', () => {
  it('stacks into one column; an open assistant takes the body and hides "Move assistant"', () => {
    const { container } = renderShell(false);
    const main = container.querySelector('main')!;
    expectPhoneRule(main.parentElement!, { flexDirection: 'column' });
    expectPhoneRule(main, { display: 'none' });
    const aside = container.querySelector('aside')!;
    expectPhoneRule(aside, { width: '100%', flexGrow: 1, flexShrink: 1 });
    expectPhoneRule(within(aside).getByRole('button', { name: 'Move assistant to the left' }), { display: 'none' });
  });

  it('negative: with the assistant collapsed, the workspace is not hidden', () => {
    const { container } = renderShell(true);
    const main = container.querySelector('main')!;
    const hide = atomicClassesOf({ [PHONE_MEDIA]: { display: 'none' } });
    expect(hide.some(c => main.classList.contains(c))).toBe(false);
  });

  it('app header: at phone width the account button is icon-only and keeps the name in its aria-label', () => {
    const longName = 'a.very.long.partner.address@outside-counsel.example.test';
    render(
      <FluentProvider theme={webLightTheme}>
        <AppHeader
          isDark={false}
          title={PARTNER_PORTAL_TITLE}
          portalUser={{ userName: longName, firstName: '', lastName: '', displayName: longName }}
        />
      </FluentProvider>
    );
    const account = screen.getByRole('button', { name: `${longName} — account menu` });
    const name = within(account).getByTestId('account-name');
    expect(name.textContent).toBe(longName);
    expectPhoneRule(name, { display: 'none' });
    // Negative: the name is hidden only inside the phone query, never unconditionally.
    const always = atomicClassesOf({ display: 'none' });
    expect(always.some(c => name.classList.contains(c))).toBe(false);
  });

  it('tab strip: tabs are 44px high and the close control is an inline 44px target', () => {
    render(
      <FluentProvider theme={webLightTheme}>
        <TabStrip
          tabs={[{ id: 'docs', title: 'My Documents', icon: DocumentRegular, closable: true }]}
          activeId="docs"
          onSelect={() => undefined}
          onClose={() => undefined}
        />
      </FluentProvider>
    );
    const tab = screen.getByRole('tab', { name: /My Documents/ });
    expectPhoneRule(tab, { minHeight: TOUCH_TARGET, boxSizing: 'border-box', maxWidth: '100%' });
    const close = screen.getByRole('button', { name: 'Close My Documents tab' });
    expectPhoneRule(close, { position: 'static', width: TOUCH_TARGET, height: TOUCH_TARGET });
  });
});
