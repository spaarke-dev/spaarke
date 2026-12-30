/**
 * R4 D-53 (#3469) - a project's Contacts section and Invite user in the record view. The standalone Project page is retired;
 * its Contacts tab was the ONLY place in the SPA with Invite user, the caller's issued grants (with Revoke) and the
 * contacts / organisations list. They live in the record view now: the `contacts` section (project only) and the `invite`
 * action in that section's header (`actions/InviteUserAction.tsx`). The assertions of the retired
 * `ProjectPage.contactGrant.test.tsx` are ported here (who may grant, the offered levels, the request, narrowing, the
 * server's own messages, Revoke), against the record view.
 *
 * What runs for real: `RecordTemplateModal`, the record read, the header toolbar, the real Contacts section (`ContactsSection`,
 * `ContactsOrganizations`, `IssuedGrantsList`), the `invite` action host, `InviteUserDialog` (a `SprkModal`) and `inviteLevelOf`.
 * Substituted: the network seams (`bffApiCall` for the record read, `getExternalUserContext` for `/me`, the contact-grant and
 * contacts / organisations calls) and the other sections (stand-ins).
 *
 * Must-fire: Collaborate and Full Access are offered Invite user and see the issued grants. Must-not-fire: View Only, a
 * `/me` that has not answered or failed, a `/me` with no entry for the project, and every record that is not a project
 * are offered neither, and the grants are not even read.
 */
import * as React from 'react';
import * as fs from 'node:fs';
import * as path from 'node:path';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

const h = vi.hoisted(() => ({
  bffApiCall: vi.fn(),
  getExternalUserContext: vi.fn(),
  grantAccessAsContact: vi.fn(),
  listContactGrants: vi.fn(),
  revokeContactGrant: vi.fn(),
  getContacts: vi.fn(),
  getOrganizations: vi.fn(),
}));

vi.mock('../src/auth/bff-client', async () => {
  const actual = await vi.importActual<typeof import('../src/auth/bff-client')>('../src/auth/bff-client');
  return {
    ...actual,
    bffApiCall: h.bffApiCall,
    getExternalUserContext: h.getExternalUserContext,
    grantAccessAsContact: h.grantAccessAsContact,
    listContactGrants: h.listContactGrants,
    revokeContactGrant: h.revokeContactGrant,
  };
});

vi.mock('../src/api/web-api-client', async () => {
  const actual = await vi.importActual<typeof import('../src/api/web-api-client')>('../src/api/web-api-client');
  return { ...actual, getContacts: h.getContacts, getOrganizations: h.getOrganizations };
});

import { AccessLevel, ApiError } from '../src/types';
import { RECORD_DETAIL_ENTITIES } from '../src/components/detail/RecordDetailFields';
import { RECORD_TEMPLATES } from '../src/components/record/recordTemplates';
import { RecordTemplateModal } from '../src/components/record/RecordTemplateModal';
import { renderRecordSection } from '../src/components/record/sections';
import { CONTACTS_INVITE_INTRO } from '../src/components/record/sections/ContactsSection';
import type { RecordSectionId, RecordTemplateConfig } from '../src/components/record/recordTemplate.types';
import { inviteActionLevelOf, inviteLevelOf, mayRevokeIssuedGrants } from '../src/components/record/recordAccess';
import { activateBackend, clearActiveBackend } from '../src/auth/backend-selection';
import { canInvite, grantableLevels } from '../src/hooks/useAccessLevel';
import { installLayout, uninstallLayout } from './jsdomLayout';

// ---------------------------------------------------------------------------
// Fixtures
// ---------------------------------------------------------------------------

const SLOW = { timeout: 60000 };
const WAIT = { timeout: 12000 };
const guid = (n: number): string => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const PROJECT = guid(101);
const MATTER = guid(201);
const ME = guid(7);

/**
 * The project entry's action flags as the BFF computes them (#3576): Collaborate and Full Access may invite and list their
 * grants (a contact in an organization), View Only may do neither. A test passes its own to model any other server answer;
 * `null` leaves the entry without flags (a BFF that predates them).
 */
const flagsOf = (level: string | null): Record<string, unknown> =>
  level === 'Collaborate' || level === 'FullAccess'
    ? { canInvite: true, canListIssuedGrants: true, canRevokeIssuedGrants: true }
    : { canInvite: false, canListIssuedGrants: false, canRevokeIssuedGrants: false };

const meOf = (
  level: string | null,
  extra: Record<string, unknown> = {},
  flags: Record<string, unknown> | null = flagsOf(level)
): Record<string, unknown> => ({
  contactId: ME,
  email: 'grantor@firm-a.example',
  projects: level === null ? [] : [{ projectId: PROJECT, accessLevel: level, ...(flags ?? {}) }],
  ...extra,
});

function install(me: Record<string, unknown> | 'fail' | 'pending'): void {
  h.getExternalUserContext.mockImplementation(async () => {
    if (me === 'fail') throw new ApiError(500, '');
    if (me === 'pending') return new Promise(() => undefined);
    return me;
  });
  h.bffApiCall.mockImplementation(async (apiPath: string, options?: RequestInit) => {
    if (apiPath.endsWith('/api/dataverse/fetch')) {
      const body = JSON.parse(String(options?.body)) as { entityName: string; fetchXml: string };
      const id = /operator="eq" value="([^"]+)"/.exec(body.fetchXml)?.[1] ?? '';
      const detail = RECORD_DETAIL_ENTITIES[body.entityName];
      const config = RECORD_TEMPLATES[body.entityName];
      return {
        entities: [
          {
            [detail.idAttribute]: id,
            [config.nameAttribute]: `${config.label} name`,
            ...(config.titleNumberAttribute ? { [config.titleNumberAttribute]: 'NUM-1' } : {}),
          },
        ],
        moreRecords: false,
      };
    }
    throw new Error(`unexpected BFF call ${apiPath}`);
  });
}

const settle = (ms = 80): Promise<void> =>
  act(async () => void (await new Promise(resolve => setTimeout(resolve, ms))));

beforeEach(() => {
  installLayout();
  for (const mock of Object.values(h)) mock.mockReset();
  h.listContactGrants.mockResolvedValue({ grants: [] });
  h.getContacts.mockResolvedValue({ items: [], truncated: false });
  h.getOrganizations.mockResolvedValue({ items: [], truncated: false });
  vi.spyOn(console, 'error').mockImplementation(() => undefined);
});

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  uninstallLayout();
});

// ---------------------------------------------------------------------------
// Harness
// ---------------------------------------------------------------------------

const standIn = (id: RecordSectionId): React.ReactNode => (
  <section aria-label={id} data-testid={`record-section-${id}`} />
);

interface OpenOptions {
  entity?: string;
  id?: string;
  config?: RecordTemplateConfig;
  onClose?: () => void;
}

/** Opens the record with the REAL Contacts section and stand-ins for every other section. */
async function openRecord(opts: OpenOptions = {}): Promise<HTMLElement> {
  const entity = opts.entity ?? 'sprk_project';
  const id = opts.id ?? PROJECT;
  render(
    <FluentProvider theme={webLightTheme}>
      <RecordTemplateModal
        open
        onClose={opts.onClose ?? (() => undefined)}
        config={opts.config ?? RECORD_TEMPLATES[entity]}
        recordIds={[id]}
        index={0}
        onIndexChange={() => undefined}
        renderSection={(section, ctx) =>
          section === 'contacts' ? renderRecordSection(section, ctx) : standIn(section)
        }
      />
    </FluentProvider>
  );
  const dialog = await screen.findByRole('dialog');
  await within(dialog).findByTestId('record-template-columns');
  return dialog;
}

const inviteButton = (dialog: HTMLElement): HTMLElement | null =>
  within(dialog).queryByRole('button', { name: 'Invite user' });

/** `/me` has answered and the section has read its contacts, and the toolbar has had time to react. */
async function settledAfterReads(): Promise<void> {
  await waitFor(() => expect(h.getExternalUserContext).toHaveBeenCalled(), WAIT);
  await waitFor(() => expect(h.getContacts).toHaveBeenCalled(), WAIT);
  await settle();
}

// ---------------------------------------------------------------------------
// Who may grant (owner C4)
// ---------------------------------------------------------------------------

describe('Contacts section: who may invite (owner C4)', () => {
  it.each(['Collaborate', 'FullAccess'])(
    '%s: Invite user is offered in the Contacts header and the issued grants are listed',
    async level => {
      install(meOf(level));
      const dialog = await openRecord();

      const button = await within(dialog).findByRole('button', { name: 'Invite user' }, WAIT);
      expect(button.closest('[data-testid="record-section-contacts"]')).not.toBeNull();
      expect(await within(dialog).findByText('Access you granted', undefined, WAIT)).toBeTruthy();
      // The retired Contacts tab's explanatory line is shown to a caller who may invite.
      expect(within(dialog).getByText(CONTACTS_INVITE_INTRO)).toBeTruthy();
      expect(CONTACTS_INVITE_INTRO).toBe('Give colleagues from your organization access to this project.');
      expect(h.listContactGrants).toHaveBeenCalledWith('project', PROJECT);
      // The contacts and organisations are read for the project too.
      expect(h.getContacts).toHaveBeenCalledWith(PROJECT);
      expect(h.getOrganizations).toHaveBeenCalled();
      // One place only: not in the record header.
      expect(
        within(within(dialog).getByTestId('record-command-bar')).queryByRole('button', { name: 'Invite user' })
      ).toBeNull();
    },
    SLOW
  );

  it(
    'View Only: no Invite user and no issued grants (not even read); the contacts and organisations are still shown',
    async () => {
      install(meOf('ViewOnly'));
      const dialog = await openRecord();
      await settledAfterReads();

      expect(within(dialog).getByRole('region', { name: 'Contacts' })).toBeTruthy();
      expect(inviteButton(dialog)).toBeNull();
      expect(within(dialog).queryByText('Access you granted')).toBeNull();
      expect(within(dialog).queryByText(CONTACTS_INVITE_INTRO)).toBeNull();
      expect(h.listContactGrants).not.toHaveBeenCalled();
      expect(h.getContacts).toHaveBeenCalledWith(PROJECT);
    },
    SLOW
  );

  it(
    'must-fire: a workforce caller (`/me` systemUserId set, even with a linked contact) at Collaborate, whose entry the BFF flags false (403 use_manage_access), gets no Invite user, no intro and no grants read',
    async () => {
      install(meOf('Collaborate', { systemUserId: guid(55) }, { canInvite: false, canListIssuedGrants: false }));
      const dialog = await openRecord();
      await settledAfterReads();

      expect(within(dialog).getByRole('region', { name: 'Contacts' })).toBeTruthy();
      expect(inviteButton(dialog)).toBeNull();
      expect(within(dialog).queryByText('Access you granted')).toBeNull();
      expect(within(dialog).queryByText(CONTACTS_INVITE_INTRO)).toBeNull();
      expect(h.listContactGrants).not.toHaveBeenCalled();
      expect(h.getContacts).toHaveBeenCalledWith(PROJECT);
    },
    SLOW
  );

  it.each([
    ['no systemUserId field', {}],
    ['systemUserId null', { systemUserId: null }],
    ['systemUserId empty', { systemUserId: '' }],
  ])(
    'must-not-fire: a contact caller (%s) at Collaborate still gets Invite user and the issued grants',
    async (_label, extra) => {
      install(meOf('Collaborate', extra));
      const dialog = await openRecord();

      expect(await within(dialog).findByRole('button', { name: 'Invite user' }, WAIT)).toBeTruthy();
      expect(await within(dialog).findByText('Access you granted', undefined, WAIT)).toBeTruthy();
      expect(h.listContactGrants).toHaveBeenCalledWith('project', PROJECT);
    },
    SLOW
  );

  describe("the server's flags decide (#3576, FR-06/07: no offered action may answer 403)", () => {
    const BACKEND = {
      customerKey: 'contoso',
      displayName: 'Contoso',
      bffBaseUrl: 'https://contoso-bff.test',
      bffAppId: 'aaaaaaaa-0000-0000-0000-00000000000a',
    };
    afterEach(() => clearActiveBackend());

    it.each([
      ['false (the grant and list routes refuse)', { canInvite: false, canListIssuedGrants: false }],
      ['null (a read the BFF could not complete)', { canInvite: null, canListIssuedGrants: null }],
      ['absent (a BFF that predates them)', null],
    ])(
      'must-fire: a Collaborate partner whose flags are %s gets no Invite user, no intro and no grants read',
      async (_label, flags) => {
        activateBackend('ciam', BACKEND);
        install(meOf('Collaborate', {}, flags));
        const dialog = await openRecord();
        await settledAfterReads();

        expect(within(dialog).getByRole('region', { name: 'Contacts' })).toBeTruthy();
        expect(inviteButton(dialog)).toBeNull();
        expect(within(dialog).queryByText('Access you granted')).toBeNull();
        expect(within(dialog).queryByText(CONTACTS_INVITE_INTRO)).toBeNull();
        expect(h.listContactGrants).not.toHaveBeenCalled();
        expect(h.getContacts).toHaveBeenCalledWith(PROJECT);
      },
      SLOW
    );

    it(
      'must-fire: a CIAM partner whose firms is absent and whose entry has no canInvite gets no Invite user (firms is not consulted)',
      async () => {
        activateBackend('ciam', BACKEND);
        install(meOf('Collaborate', {}, { canListIssuedGrants: true }));
        const dialog = await openRecord();

        expect(await within(dialog).findByText('Access you granted', undefined, WAIT)).toBeTruthy();
        await settle();
        expect(inviteButton(dialog)).toBeNull();
        expect(within(dialog).queryByText(CONTACTS_INVITE_INTRO)).toBeNull();
      },
      SLOW
    );

    it(
      'must-fire: a partner in no organization (canInvite false, canListIssuedGrants true: 403 no_organization) gets no Invite user and no intro, but still sees what it granted',
      async () => {
        activateBackend('ciam', BACKEND);
        install(meOf('Collaborate', { firms: [] }, { canInvite: false, canListIssuedGrants: true }));
        const dialog = await openRecord();

        expect(await within(dialog).findByText('Access you granted', undefined, WAIT)).toBeTruthy();
        await settle();
        expect(inviteButton(dialog)).toBeNull();
        expect(within(dialog).queryByText(CONTACTS_INVITE_INTRO)).toBeNull();
        // The list route asks no organization, so the grants stay readable and revocable.
        expect(h.listContactGrants).toHaveBeenCalledWith('project', PROJECT);
      },
      SLOW
    );

    it(
      'must-not-fire (capability restored): a workforce-plane contact whose entry the BFF flags canInvite true gets Invite user and the issued grants',
      async () => {
        activateBackend('workforce', BACKEND);
        install(meOf('Collaborate', {}, { canInvite: true, canListIssuedGrants: true }));
        const dialog = await openRecord();

        expect(await within(dialog).findByRole('button', { name: 'Invite user' }, WAIT)).toBeTruthy();
        expect(await within(dialog).findByText('Access you granted', undefined, WAIT)).toBeTruthy();
        expect(within(dialog).getByText(CONTACTS_INVITE_INTRO)).toBeTruthy();
        expect(h.listContactGrants).toHaveBeenCalledWith('project', PROJECT);
      },
      SLOW
    );

    it.each([
      ['firms empty', { firms: [] }],
      ['firms absent', {}],
      ['firms null', { firms: null }],
    ])(
      'must-not-fire: a partner flagged canInvite true with %s still gets Invite user (the flag, not firms, decides)',
      async (_label, extra) => {
        activateBackend('ciam', BACKEND);
        install(meOf('Collaborate', extra, { canInvite: true, canListIssuedGrants: true }));
        const dialog = await openRecord();

        expect(await within(dialog).findByRole('button', { name: 'Invite user' }, WAIT)).toBeTruthy();
        expect(within(dialog).getByText(CONTACTS_INVITE_INTRO)).toBeTruthy();
      },
      SLOW
    );

    const ONE_GRANT = {
      grants: [
        {
          accessRecordId: 'g-1',
          contactId: 'c-colleague',
          fullName: 'Casey Colleague',
          email: 'colleague@firm-a.example',
          accessLevel: AccessLevel.ViewOnly,
          expiryDate: null,
        },
      ],
    };

    it.each([
      ['false (a workforce role without Write on the grant row)', false],
      ['null', null],
      ['absent', undefined],
    ])(
      'must-fire (F1): with canListIssuedGrants true and canRevokeIssuedGrants %s the list shows without Revoke',
      async (_label, revoke) => {
        activateBackend('workforce', BACKEND);
        install(
          meOf(
            'Collaborate',
            {},
            {
              canInvite: true,
              canListIssuedGrants: true,
              ...(revoke === undefined ? {} : { canRevokeIssuedGrants: revoke }),
            }
          )
        );
        h.listContactGrants.mockResolvedValue(ONE_GRANT);
        const dialog = await openRecord();

        expect(await within(dialog).findByText('Casey Colleague', undefined, WAIT)).toBeTruthy();
        await settle();
        expect(within(dialog).queryByRole('button', { name: /Revoke access for/ })).toBeNull();
      },
      SLOW
    );

    it(
      'must-not-fire: with canRevokeIssuedGrants true each row offers Revoke',
      async () => {
        activateBackend('workforce', BACKEND);
        install(meOf('Collaborate', {}, { canListIssuedGrants: true, canRevokeIssuedGrants: true }));
        h.listContactGrants.mockResolvedValue(ONE_GRANT);
        const dialog = await openRecord();

        expect(
          await within(dialog).findByRole('button', { name: /Revoke access for Casey Colleague/ }, WAIT)
        ).toBeTruthy();
      },
      SLOW
    );

    it(
      'must-fire (no second rule, uac-r2 review of #3630): an entry that says canInvite and canListIssuedGrants true at a View Only display level offers Invite user and reads the grants',
      async () => {
        // The display level counts Create; the route's grant ceiling needs only Read and Write. The flags are the route's answer,
        // so the display level must not hide what they allow.
        activateBackend('ciam', BACKEND);
        install(meOf('ViewOnly', {}, { canInvite: true, canListIssuedGrants: true }));
        const dialog = await openRecord();
        await settledAfterReads();

        expect(inviteButton(dialog)).not.toBeNull();
        await waitFor(() => expect(h.listContactGrants).toHaveBeenCalled());
      },
      SLOW
    );

    it(
      'must-not-fire: an entry whose projectId is upper-case still offers Invite user',
      async () => {
        activateBackend('ciam', BACKEND);
        install({
          contactId: ME,
          email: 'grantor@firm-a.example',
          projects: [
            {
              projectId: PROJECT.toUpperCase(),
              accessLevel: 'Collaborate',
              canInvite: true,
              canListIssuedGrants: true,
            },
          ],
        });
        const dialog = await openRecord();

        expect(await within(dialog).findByRole('button', { name: 'Invite user' }, WAIT)).toBeTruthy();
      },
      SLOW
    );

    it('mayRevokeIssuedGrants: only an explicit true on the project entry', () => {
      const ctx = (flags: Record<string, unknown> | null) => meOf('Collaborate', {}, flags) as never;
      expect(mayRevokeIssuedGrants('projects', PROJECT, ctx({ canRevokeIssuedGrants: true }))).toBe(true);
      expect(mayRevokeIssuedGrants('projects', PROJECT.toUpperCase(), ctx({ canRevokeIssuedGrants: true }))).toBe(true);
      expect(mayRevokeIssuedGrants('projects', PROJECT, ctx({ canRevokeIssuedGrants: false }))).toBe(false);
      expect(mayRevokeIssuedGrants('projects', PROJECT, ctx({ canListIssuedGrants: true }))).toBe(false);
      expect(mayRevokeIssuedGrants('matters', PROJECT, ctx({ canRevokeIssuedGrants: true }))).toBe(false);
      expect(mayRevokeIssuedGrants('projects', PROJECT, null)).toBe(false);
      expect(mayRevokeIssuedGrants('projects', PROJECT, { contactId: ME, email: 'x', projects: null } as never)).toBe(
        false
      );
    });

    it('inviteLevelOf and inviteActionLevelOf: only the entry flags change the answer', () => {
      const ctx = (flags: Record<string, unknown> | null, extra: Record<string, unknown> = {}) =>
        meOf('FullAccess', extra, flags) as never;
      expect(inviteActionLevelOf('projects', PROJECT, ctx({ canInvite: true }))).toBe(AccessLevel.FullAccess);
      expect(inviteActionLevelOf('projects', PROJECT, ctx({ canInvite: false }))).toBeUndefined();
      expect(inviteActionLevelOf('projects', PROJECT, ctx({ canInvite: null }))).toBeUndefined();
      expect(inviteActionLevelOf('projects', PROJECT, ctx(null))).toBeUndefined();
      // The list flag is its own: the invite flag does not open the list, nor the list flag the invite.
      expect(inviteLevelOf('projects', PROJECT, ctx({ canListIssuedGrants: true }))).toBe(AccessLevel.FullAccess);
      expect(inviteLevelOf('projects', PROJECT, ctx({ canInvite: true }))).toBeUndefined();
      expect(inviteActionLevelOf('projects', PROJECT, ctx({ canListIssuedGrants: true }))).toBeUndefined();
      // firms is not consulted either way.
      expect(inviteActionLevelOf('projects', PROJECT, ctx({ canInvite: true }, { firms: [] }))).toBe(
        AccessLevel.FullAccess
      );
      expect(
        inviteActionLevelOf(
          'projects',
          PROJECT,
          ctx({ canInvite: false }, { firms: [{ firmId: guid(31), name: 'F' }] })
        )
      ).toBeUndefined();
    });
  });

  it.each([
    ['/me failed', 'fail' as const],
    ['/me has not answered', 'pending' as const],
    ['/me has no entry for this project', meOf(null)],
    ['/me names an unrecognised level', meOf('Superuser')],
    [
      '/me names a level only for another project',
      { ...meOf(null), projects: [{ projectId: guid(999), accessLevel: 'FullAccess' }] },
    ],
  ])(
    'must-not-fire: %s -> no Invite user and no issued grants read (fail closed)',
    async (_label, me) => {
      install(me);
      const dialog = await openRecord();
      await waitFor(() => expect(h.getContacts).toHaveBeenCalled(), WAIT);
      await waitFor(() => expect(h.getExternalUserContext).toHaveBeenCalled(), WAIT);
      await settle(150);

      expect(inviteButton(dialog)).toBeNull();
      expect(within(dialog).queryByText('Access you granted')).toBeNull();
      expect(h.listContactGrants).not.toHaveBeenCalled();
    },
    SLOW
  );

  it(
    'must-not-fire: a record that is not a project has no Contacts section and no Invite user, even when a (mis)config lists them and /me names a level',
    async () => {
      install(meOf('FullAccess', { records: [{ recordType: 'matter', recordId: MATTER, accessLevel: 'FullAccess' }] }));
      const matter = RECORD_TEMPLATES.sprk_matter;
      const misconfigured: RecordTemplateConfig = {
        ...matter,
        left: [...matter.left, 'contacts'],
        sectionActions: { ...matter.sectionActions, contacts: ['invite'] },
      };
      const dialog = await openRecord({ entity: 'sprk_matter', id: MATTER, config: misconfigured });
      await waitFor(() => expect(h.getExternalUserContext).toHaveBeenCalled(), WAIT);
      await settle(150);

      expect(within(dialog).queryByRole('region', { name: 'Contacts' })).toBeNull();
      expect(inviteButton(dialog)).toBeNull();
      expect(h.getContacts).not.toHaveBeenCalled();
      expect(h.listContactGrants).not.toHaveBeenCalled();
    },
    SLOW
  );

  it('the real project and matter templates: only the project lists Contacts and Invite user', async () => {
    install(meOf('Collaborate'));
    expect(RECORD_TEMPLATES.sprk_project.left).toContain('contacts');
    expect(RECORD_TEMPLATES.sprk_project.sectionActions?.contacts).toEqual(['invite']);
    for (const [entity, c] of Object.entries(RECORD_TEMPLATES)) {
      if (entity !== 'sprk_project') expect([...c.left, ...c.right]).not.toContain('contacts');
    }
  });

  it('inviteLevelOf and the capability helpers agree: Collaborate and Full Access, levels at or below the caller', () => {
    const ctx = (level: string | null) => meOf(level) as never;
    expect(inviteLevelOf('projects', PROJECT, ctx('Collaborate'))).toBe(AccessLevel.Collaborate);
    expect(inviteLevelOf('projects', PROJECT.toUpperCase(), ctx('FullAccess'))).toBe(AccessLevel.FullAccess);
    expect(inviteLevelOf('projects', PROJECT, ctx('ViewOnly'))).toBeUndefined();
    expect(inviteLevelOf('projects', PROJECT, ctx(null))).toBeUndefined();
    expect(inviteLevelOf('projects', PROJECT, null)).toBeUndefined();
    expect(inviteLevelOf('matters', PROJECT, ctx('FullAccess'))).toBeUndefined();
    expect(inviteLevelOf(undefined, PROJECT, ctx('FullAccess'))).toBeUndefined();
    // uac-r2 review of #3630: the FLAG alone decides. Must-fire: a true flag on a level the client cannot read, or on a
    // display level of View Only (it counts Create; the route's grant ceiling needs only Read and Write), still offers
    // Invite and the list, with Collaborate as the dialog's ceiling (a true flag means the route grants Collaborate or higher).
    expect(inviteActionLevelOf('projects', PROJECT, meOf('Superuser', {}, { canInvite: true }) as never)).toBe(
      AccessLevel.Collaborate
    );
    expect(inviteActionLevelOf('projects', PROJECT, meOf('ViewOnly', {}, { canInvite: true }) as never)).toBe(
      AccessLevel.Collaborate
    );
    expect(inviteLevelOf('projects', PROJECT, meOf('ViewOnly', {}, { canListIssuedGrants: true }) as never)).toBe(
      AccessLevel.Collaborate
    );
    // Must-not-fire: a Full Access caller keeps Full Access as the ceiling; a false flag on Full Access hides both.
    expect(inviteActionLevelOf('projects', PROJECT, meOf('FullAccess', {}, { canInvite: true }) as never)).toBe(
      AccessLevel.FullAccess
    );
    expect(
      inviteActionLevelOf('projects', PROJECT, meOf('FullAccess', {}, { canInvite: false }) as never)
    ).toBeUndefined();
    expect(
      inviteLevelOf('projects', PROJECT, meOf('FullAccess', {}, { canListIssuedGrants: false }) as never)
    ).toBeUndefined();
    // A workforce systemuser is refused by the BFF's flags (the grantor filter's use_manage_access); a contact with a per-record
    // level the BFF flags is offered it. The client reads the flag, not systemUserId.
    const withExtra = (extra: Record<string, unknown>, flags: Record<string, unknown> | null) =>
      meOf('FullAccess', extra, flags) as never;
    const refused = { canInvite: false, canListIssuedGrants: false };
    expect(inviteLevelOf('projects', PROJECT, withExtra({ systemUserId: guid(55) }, refused))).toBeUndefined();
    expect(
      inviteLevelOf('projects', PROJECT, withExtra({ systemUserId: guid(55), writeAccessPerRecord: true }, refused))
    ).toBe(undefined);
    expect(inviteLevelOf('projects', PROJECT, withExtra({ writeAccessPerRecord: true }, flagsOf('FullAccess')))).toBe(
      AccessLevel.FullAccess
    );

    expect(canInvite(AccessLevel.ViewOnly)).toBe(false);
    expect(canInvite(AccessLevel.Collaborate)).toBe(true);
    expect(grantableLevels(AccessLevel.Collaborate)).toEqual([AccessLevel.ViewOnly, AccessLevel.Collaborate]);
    expect(grantableLevels(AccessLevel.FullAccess)).toEqual([
      AccessLevel.ViewOnly,
      AccessLevel.Collaborate,
      AccessLevel.FullAccess,
    ]);
    expect(grantableLevels(AccessLevel.ViewOnly)).toEqual([]);
  });
});

// ---------------------------------------------------------------------------
// The grant dialog: a SprkModal child of the record (ADR-050, FR-03), owner Q1 / Q2
// ---------------------------------------------------------------------------

describe('Invite user dialog', () => {
  /** Focuses the header button (as a keyboard user would), activates it and returns the dialog it opened. */
  async function openDialog(
    level: string,
    onClose: () => void = vi.fn()
  ): Promise<{ record: HTMLElement; button: HTMLElement; child: HTMLElement; onClose: () => void }> {
    install(meOf(level));
    const record = await openRecord({ onClose });
    const button = await within(record).findByRole('button', { name: 'Invite user' }, WAIT);
    button.focus();
    fireEvent.click(button);
    const child = await screen.findByRole('dialog', { name: 'Grant a colleague access' });
    await within(child).findByRole('combobox', { hidden: true });
    // Past the record modal's aria-hidden pass: the open child must be reachable.
    await settle(350);
    expect(child.closest('[aria-hidden="true"]')).toBeNull();
    return { record, button, child, onClose };
  }

  it(
    'opens inside the record with Cancel in the left footer slot and Grant access on the right',
    async () => {
      const { child } = await openDialog('Collaborate');

      const cancel = within(child).getByRole('button', { name: 'Cancel' });
      const primary = within(child).getByRole('button', { name: 'Grant access' });
      const startSlot = cancel.parentElement as HTMLElement;
      const slots = Array.from((startSlot.parentElement as HTMLElement).children);
      expect(slots).toHaveLength(2);
      expect(slots[0]).toBe(startSlot);
      expect(slots[1].contains(primary)).toBe(true);
      expect(slots[0].contains(primary)).toBe(false);
    },
    SLOW
  );

  it(
    'Esc with the form open closes neither the dialog nor the record and keeps the address; Cancel closes it with focus back on Invite user; Esc then closes the record',
    async () => {
      const onClose = vi.fn();
      const { record, button, child } = await openDialog('Collaborate', onClose);
      const email = within(child).getByRole('textbox', { hidden: true }) as HTMLInputElement;
      fireEvent.change(email, { target: { value: 'half.typed@firm-a.example' } });
      email.focus();
      expect(child.contains(document.activeElement)).toBe(true);

      fireEvent.keyDown(document.activeElement as Element, { key: 'Escape' });
      await settle(150);
      expect(screen.getByRole('dialog', { name: 'Grant a colleague access' })).toBe(child);
      expect(email.value).toBe('half.typed@firm-a.example');
      expect(document.body.contains(record)).toBe(true);
      expect(onClose).not.toHaveBeenCalled();

      fireEvent.click(within(child).getByRole('button', { name: 'Cancel' }));
      await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Grant a colleague access' })).toBeNull());
      await waitFor(() => expect(document.activeElement).toBe(button));
      expect(onClose).not.toHaveBeenCalled();
      expect(h.grantAccessAsContact).not.toHaveBeenCalled();

      fireEvent.keyDown(document.activeElement as Element, { key: 'Escape' });
      await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    },
    SLOW
  );

  it(
    'the x closes it too, with focus back on Invite user',
    async () => {
      const { button, child } = await openDialog('Collaborate');
      fireEvent.click(within(child).getByRole('button', { name: 'Close' }));
      await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Grant a colleague access' })).toBeNull());
      await waitFor(() => expect(document.activeElement).toBe(button));
    },
    SLOW
  );

  it(
    'offers a Collaborate caller only View Only and Collaborate',
    async () => {
      const { child } = await openDialog('Collaborate');
      expect(
        within(child)
          .getAllByRole('option', { hidden: true })
          .map(o => o.textContent)
      ).toEqual(['View Only', 'Collaborate']);
    },
    SLOW
  );

  it(
    'offers a Full Access caller every level',
    async () => {
      const { child } = await openDialog('FullAccess');
      expect(
        within(child)
          .getAllByRole('option', { hidden: true })
          .map(o => o.textContent)
      ).toEqual(['View Only', 'Collaborate', 'Full Access']);
    },
    SLOW
  );

  it(
    'posts the colleague by email to the contact-side route (no organization member), shows success, and re-reads the issued grants',
    async () => {
      h.grantAccessAsContact.mockResolvedValue({
        accessRecordId: 'g-1',
        granteeContactId: 'c-colleague',
        grantedAccessLevel: AccessLevel.Collaborate,
        narrowed: false,
        expiryDate: '2027-01-02',
        expiryNarrowed: false,
      });
      const { child } = await openDialog('Collaborate');
      await waitFor(() => expect(h.listContactGrants).toHaveBeenCalledTimes(1), WAIT);

      fireEvent.change(within(child).getByRole('textbox', { hidden: true }), {
        target: { value: 'colleague@firm-a.example' },
      });
      fireEvent.change(within(child).getByRole('combobox', { hidden: true }), {
        target: { value: String(AccessLevel.Collaborate) },
      });
      fireEvent.click(within(child).getByRole('button', { name: /Grant access/, hidden: true }));

      await screen.findByText(/now has/);
      expect(h.grantAccessAsContact).toHaveBeenCalledWith({
        recordType: 'project',
        recordId: PROJECT,
        granteeEmail: 'colleague@firm-a.example',
        accessLevel: AccessLevel.Collaborate,
      });
      expect(Object.keys(h.grantAccessAsContact.mock.calls[0][0])).not.toContain('organizationId');
      // The list refreshes after a grant (initial load + one reload), which is the Contacts section re-reading.
      await waitFor(() => expect(h.listContactGrants).toHaveBeenCalledTimes(2), WAIT);
      // Done closes the dialog; the record is still open.
      fireEvent.click(within(child).getByRole('button', { name: 'Done' }));
      await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Access granted' })).toBeNull());
    },
    SLOW
  );

  it(
    'a grant in flight holds the record: Close is disabled and the dialog cannot be cancelled, until it settles',
    async () => {
      let finish: (value: unknown) => void = () => undefined;
      h.grantAccessAsContact.mockImplementation(() => new Promise(resolve => (finish = resolve)));
      const { record, child } = await openDialog('Collaborate');
      fireEvent.change(within(child).getByRole('textbox', { hidden: true }), {
        target: { value: 'colleague@firm-a.example' },
      });
      fireEvent.click(within(child).getByRole('button', { name: /Grant access/, hidden: true }));

      const recordClose = within(record).getByText('Close').closest('button') as HTMLButtonElement;
      await waitFor(() => expect(recordClose.disabled).toBe(true), WAIT);
      expect((within(child).getByRole('button', { name: 'Cancel', hidden: true }) as HTMLButtonElement).disabled).toBe(
        true
      );

      await act(async () =>
        finish({
          accessRecordId: 'g-1',
          granteeContactId: 'c',
          grantedAccessLevel: AccessLevel.ViewOnly,
          narrowed: false,
          expiryDate: null,
          expiryNarrowed: false,
        })
      );
      await waitFor(() => expect(recordClose.disabled).toBe(false), WAIT);
    },
    SLOW
  );

  it(
    'reports narrowing and a shortened expiry',
    async () => {
      h.grantAccessAsContact.mockResolvedValue({
        accessRecordId: 'g-2',
        granteeContactId: 'c-colleague',
        grantedAccessLevel: AccessLevel.Collaborate,
        narrowed: true,
        expiryDate: '2026-11-01',
        expiryNarrowed: true,
      });
      const { child } = await openDialog('Collaborate');
      fireEvent.change(within(child).getByRole('textbox', { hidden: true }), {
        target: { value: 'colleague@firm-a.example' },
      });
      fireEvent.click(within(child).getByRole('button', { name: /Grant access/, hidden: true }));

      expect(await screen.findByText(/You can give at most your own access/)).toBeTruthy();
      expect(screen.getByText(/when your own access to this project ends/)).toBeTruthy();
    },
    SLOW
  );

  it(
    "shows the server's refusal message verbatim, with Cancel on the left and Try again on the right",
    async () => {
      const detail =
        'new.person@firm-a.example is not yet a member of your organization in this system; ask the record’s team to add them. Nothing was granted.';
      h.grantAccessAsContact.mockRejectedValue(
        new ApiError(
          422,
          JSON.stringify({ status: 422, detail, reasonCode: 'sdap.access.contact_grant.grantee_not_in_organization' })
        )
      );
      const { child } = await openDialog('FullAccess');
      fireEvent.change(within(child).getByRole('textbox', { hidden: true }), {
        target: { value: 'new.person@firm-a.example' },
      });
      fireEvent.click(within(child).getByRole('button', { name: /Grant access/, hidden: true }));

      expect(await screen.findByText(detail)).toBeTruthy();
      const cancel = within(child).getByRole('button', { name: 'Cancel', hidden: true });
      const tryAgain = within(child).getByRole('button', { name: 'Try again', hidden: true });
      const slots = Array.from(((cancel.parentElement as HTMLElement).parentElement as HTMLElement).children);
      expect(slots[0].contains(cancel)).toBe(true);
      expect(slots[1].contains(tryAgain)).toBe(true);
      // Try again goes back to the form.
      fireEvent.click(tryAgain);
      expect(await within(child).findByRole('button', { name: /Grant access/, hidden: true })).toBeTruthy();
    },
    SLOW
  );
});

// ---------------------------------------------------------------------------
// The caller's issued grants (ported from ProjectPage.contactGrant.test.tsx)
// ---------------------------------------------------------------------------

describe('Issued grants list in the Contacts section', () => {
  it(
    "lists the caller's grants and revokes one by id",
    async () => {
      h.revokeContactGrant.mockResolvedValue({
        accessRecordId: 'g-9',
        deactivatedCount: 1,
        accessRemainsFromOthers: true,
      });
      install(meOf('Collaborate'));
      h.listContactGrants.mockResolvedValue({
        grants: [
          {
            accessRecordId: 'g-9',
            contactId: 'c-colleague',
            fullName: 'Casey Colleague',
            email: 'colleague@firm-a.example',
            accessLevel: AccessLevel.ViewOnly,
            expiryDate: '2027-01-02',
          },
        ],
      });
      const dialog = await openRecord();

      fireEvent.click(await within(dialog).findByRole('button', { name: /Revoke access for Casey Colleague/ }, WAIT));

      await waitFor(() => expect(h.revokeContactGrant).toHaveBeenCalledWith('g-9'));
      expect(await within(dialog).findByText(/They still have access someone else gave them/)).toBeTruthy();
    },
    SLOW
  );

  it(
    'shows a revoke refusal message verbatim',
    async () => {
      install(meOf('FullAccess'));
      h.listContactGrants.mockResolvedValue({
        grants: [
          {
            accessRecordId: 'g-8',
            contactId: 'c',
            fullName: 'Casey',
            email: null,
            accessLevel: 100000000,
            expiryDate: null,
          },
        ],
      });
      h.revokeContactGrant.mockRejectedValue(
        new ApiError(404, JSON.stringify({ detail: 'No access that you granted was found with this id.' }))
      );
      const dialog = await openRecord();

      fireEvent.click(await within(dialog).findByRole('button', { name: /Revoke access for Casey/ }, WAIT));

      expect(await within(dialog).findByText('No access that you granted was found with this id.')).toBeTruthy();
    },
    SLOW
  );

  it(
    'after a revoke refused because someone else took the grant over, shows the message and re-reads the list',
    async () => {
      install(meOf('Collaborate'));
      h.listContactGrants
        .mockResolvedValueOnce({
          grants: [
            {
              accessRecordId: 'g-7',
              contactId: 'c-colleague',
              fullName: 'Casey Colleague',
              email: 'colleague@firm-a.example',
              accessLevel: AccessLevel.ViewOnly,
              expiryDate: '2027-01-02',
            },
          ],
        })
        .mockResolvedValue({ grants: [] });
      const managedElsewhere =
        "This person already has access to this record that was granted by someone else; ask them or the record's team " +
        'to change it. Nothing was changed.';
      h.revokeContactGrant.mockRejectedValue(
        new ApiError(
          409,
          JSON.stringify({ detail: managedElsewhere, reasonCode: 'sdap.access.contact_grant.managed_elsewhere' })
        )
      );
      const dialog = await openRecord();

      fireEvent.click(await within(dialog).findByRole('button', { name: /Revoke access for Casey Colleague/ }, WAIT));

      expect(await within(dialog).findByText(managedElsewhere)).toBeTruthy();
      await waitFor(() => expect(h.listContactGrants).toHaveBeenCalledTimes(2));
      expect(await within(dialog).findByText('You have not given anyone access to this project.')).toBeTruthy();
      expect(within(dialog).queryByRole('button', { name: /Revoke access for Casey Colleague/ })).toBeNull();
    },
    SLOW
  );
});

describe('No call to the internal Manage Access group', () => {
  it('no source file in the external SPA names /api/v1/external-access', () => {
    const root = path.resolve(__dirname, '../src');
    const offenders: string[] = [];
    const walk = (dir: string): void => {
      for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
        const full = path.join(dir, entry.name);
        if (entry.isDirectory()) {
          walk(full);
        } else if (
          /\.(ts|tsx)$/.test(entry.name) &&
          fs.readFileSync(full, 'utf8').includes('/api/v1/external-access')
        ) {
          offenders.push(path.relative(root, full));
        }
      }
    };
    walk(root);

    expect(offenders).toEqual([]);
  });
});
