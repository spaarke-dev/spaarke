/**
 * Task 146 (owner 2026-11-30, the green "Saved to Spaarke" card): View Document, Open record and Copy Link are ONE icon
 * group at the TOP RIGHT of the card, on the title row, each a different icon — a document, the filed record's own
 * entity icon (ADR-025: Matter = Briefcase), a link — instead of View Document + Copy Link at the bottom and a second
 * "open" icon beside "Filed to".
 *
 * Real SaveFlow; the card is reached through an already-saved document (a resolved identity), with only fetch, SSE, the
 * Profile section, the Related-to picker and the browser launcher doubled.
 */
import { render, screen, within, fireEvent, act } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import {
  BriefcaseRegular,
  ClipboardTaskRegular,
  DocumentRegular,
  LinkRegular,
  OpenRegular,
} from '@fluentui/react-icons';
import { SaveFlow } from '../SaveFlow';
import { entityIcon, ENTITY_ICONS } from '../EntityPicker';
import type { DocumentIdentityState, ResolvedRelatedRecord } from '../../services/documentIdentityService';
import { openRecord } from '../../services/openRecordLauncher';

jest.mock('../DocumentProfileSection', () => ({ DocumentProfileSection: () => null }));
jest.mock('../RelatedToPicker', () => ({ RelatedToPicker: () => null }));
jest.mock('../../services/SseClient', () => ({
  createSseConnection: jest.fn(() => ({ close: jest.fn() })),
}));
// Only `openRecord` is doubled; the link builders (`buildOpenRecordUrl`, which Copy Link needs) stay real.
jest.mock('../../services/openRecordLauncher', () => ({
  ...jest.requireActual('../../services/openRecordLauncher'),
  openRecord: jest.fn(),
}));

const mockOpenRecord = openRecord as jest.MockedFunction<typeof openRecord>;
const writeText = jest.fn();
Object.assign(navigator, { clipboard: { writeText } });

const mockFetch = jest.fn();
global.fetch = mockFetch;

Object.defineProperty(global.crypto, 'subtle', {
  configurable: true,
  value: { digest: jest.fn(async () => new Uint8Array(32).buffer) },
});

const ORG_URL = 'https://contoso.crm.dynamics.com';
const originalOrgUrl = process.env.ORG_URL;
const DOCUMENT_ID = '8c135b45-5da8-f111-aaab-7ced8ddc4a05';

const MATTER: ResolvedRelatedRecord = {
  entityType: 'sprk_matter',
  id: '22222222-2222-2222-2222-222222222222',
  name: 'MAT-000777',
  displayName: 'Gamma Merger',
  number: 'MAT-000777',
};
const PROJECT: ResolvedRelatedRecord = { ...MATTER, entityType: 'sprk_project', displayName: 'Project Zed' };

const resolved = (relatedRecord: ResolvedRelatedRecord | null): DocumentIdentityState => ({
  kind: 'resolved',
  documentId: DOCUMENT_ID,
  documentName: 'Engagement Letter',
  fileName: 'Engagement Letter.docx',
  relatedRecord,
});

function renderPane(identity: DocumentIdentityState, canOpenRecord = true) {
  return render(
    <FluentProvider theme={webLightTheme}>
      <SaveFlow
        hostType="word"
        itemId="https://contoso.sharepoint.com/Engagement%20Letter.docx"
        itemName="Engagement Letter"
        documentContentBase64="UEsDBBQAAAAIAAAAIQA="
        getAccessToken={jest.fn().mockResolvedValue('token')}
        apiBaseUrl="https://bff"
        canOpenRecord={canOpenRecord}
        documentIdentity={identity}
        onRetryDocumentIdentity={jest.fn()}
      />
    </FluentProvider>
  );
}

/** The `d` attributes of an element's SVG paths, joined — a stable fingerprint of which icon it draws. */
const iconOf = (el: HTMLElement): string =>
  Array.from(el.querySelectorAll('svg path'))
    .map(p => p.getAttribute('d'))
    .join('|');

/** The fingerprint of an icon element drawn on its own. */
function fingerprintOf(icon: React.ReactElement): string {
  const { container, unmount } = render(icon);
  const fp = iconOf(container);
  unmount();
  return fp;
}

beforeEach(() => {
  jest.clearAllMocks();
  mockFetch.mockReset();
  mockFetch.mockResolvedValue({ ok: true, status: 200, json: async () => ({ data: {} }) });
  mockOpenRecord.mockReturnValue({ opened: true });
  writeText.mockResolvedValue(undefined);
  process.env.ORG_URL = ORG_URL;
});

afterEach(() => {
  jest.useRealTimers();
});

afterAll(() => {
  if (originalOrgUrl === undefined) delete process.env.ORG_URL;
  else process.env.ORG_URL = originalOrgUrl;
});

describe('SaveFlow saved card — one icon group, top right (task 146)', () => {
  it('puts View Document, Open record and Copy Link in one group on the title row, in that order', () => {
    renderPane(resolved(MATTER));

    const group = screen.getByTestId('saved-bar-actions');
    const title = screen.getByText('Saved to Spaarke');
    // Same row: the group and the title share a parent, the title first (so the group sits to its right).
    expect(group.parentElement).toBe(title.parentElement);
    expect(title.compareDocumentPosition(group) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();

    const names = within(group)
      .getAllByRole('button')
      .map(b => b.getAttribute('aria-label'));
    expect(names).toEqual(['View Document', 'Open Gamma Merger in Spaarke', 'Copy Link']);
  });

  it('draws three different icons: a document, the matter Briefcase, and a link (never Open, never Copy)', () => {
    renderPane(resolved(MATTER));

    const view = iconOf(screen.getByTestId('saved-bar-view-document'));
    const open = iconOf(screen.getByTestId('saved-bar-open-filed-record'));
    const copy = iconOf(screen.getByTestId('saved-bar-copy-link'));

    expect(view).toBe(fingerprintOf(<DocumentRegular />));
    expect(open).toBe(fingerprintOf(<BriefcaseRegular />));
    expect(copy).toBe(fingerprintOf(<LinkRegular />));
    expect(new Set([view, open, copy]).size).toBe(3);
    expect(view).not.toBe(fingerprintOf(<OpenRegular />));
  });

  it('Open record shows the filed record own icon: a project is not a matter', () => {
    renderPane(resolved(PROJECT));

    const open = iconOf(screen.getByTestId('saved-bar-open-filed-record'));
    expect(open).toBe(fingerprintOf(<ClipboardTaskRegular />));
    expect(open).not.toBe(fingerprintOf(<BriefcaseRegular />));
  });

  it('removes the old open button from beside "Filed to" and from the bottom actions row', () => {
    renderPane(resolved(MATTER));

    const filedLine = screen.getByText('Gamma Merger').closest('div') as HTMLElement;
    expect(filedLine).toHaveTextContent('Filed to Gamma Merger (MAT-000777).');
    expect(within(filedLine).queryByRole('button')).toBeNull();
    // Exactly one of each button in the whole card.
    expect(screen.getAllByRole('button', { name: 'Open Gamma Merger in Spaarke' })).toHaveLength(1);
    expect(screen.getAllByRole('button', { name: 'View Document' })).toHaveLength(1);
    expect(screen.getAllByRole('button', { name: 'Copy Link' })).toHaveLength(1);
  });

  it('hides (never disables) Open record when the document is filed to no record', () => {
    renderPane(resolved(null));

    expect(screen.getByText('Not filed to a record yet.')).toBeInTheDocument();
    expect(screen.queryByTestId('saved-bar-open-filed-record')).toBeNull();
    expect(screen.getByRole('button', { name: 'View Document' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'Copy Link' })).toBeEnabled();
  });

  it('hides View Document and Open record when the host cannot open a tab; Copy Link stays', () => {
    renderPane(resolved(MATTER), false);

    expect(screen.queryByRole('button', { name: 'View Document' })).toBeNull();
    expect(screen.queryByTestId('saved-bar-open-filed-record')).toBeNull();
    expect(screen.getByRole('button', { name: 'Copy Link' })).toBeEnabled();
  });

  it('hides all three, and the group itself, when ORG_URL is not configured', () => {
    delete process.env.ORG_URL;
    renderPane(resolved(MATTER));

    expect(screen.getByText('Saved to Spaarke')).toBeInTheDocument();
    expect(screen.queryByTestId('saved-bar-actions')).toBeNull();
    expect(screen.queryByRole('button', { name: 'View Document' })).toBeNull();
    expect(screen.queryByTestId('saved-bar-open-filed-record')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Copy Link' })).toBeNull();
  });

  it('Open record opens the filed record; View Document shows "Opened" (a check) for ~2 s then reverts', () => {
    renderPane(resolved(MATTER));

    fireEvent.click(screen.getByTestId('saved-bar-open-filed-record'));
    expect(mockOpenRecord).toHaveBeenCalledWith(
      expect.objectContaining({ entityType: 'sprk_matter', recordId: MATTER.id })
    );

    jest.useFakeTimers();
    const before = iconOf(screen.getByTestId('saved-bar-view-document'));
    fireEvent.click(screen.getByRole('button', { name: 'View Document' }));
    const done = screen.getByRole('button', { name: 'Opened' });
    expect(iconOf(done)).not.toBe(before);
    act(() => {
      jest.advanceTimersByTime(2100);
    });
    expect(screen.getByRole('button', { name: 'View Document' })).toBeInTheDocument();
  });

  it('Copy Link shows "Copied" (a check) for ~2 s then reverts to the link icon', async () => {
    renderPane(resolved(MATTER));
    const linkIcon = iconOf(screen.getByTestId('saved-bar-copy-link'));

    jest.useFakeTimers();
    fireEvent.click(screen.getByRole('button', { name: 'Copy Link' }));
    await act(async () => {
      await Promise.resolve();
    });
    expect(writeText).toHaveBeenCalled();
    const done = screen.getByRole('button', { name: 'Copied' });
    expect(iconOf(done)).not.toBe(linkIcon);
    act(() => {
      jest.advanceTimersByTime(2100);
    });
    expect(iconOf(screen.getByRole('button', { name: 'Copy Link' }))).toBe(linkIcon);
  });

  it('an open failure still shows its reason under "Filed to"', () => {
    mockOpenRecord.mockReturnValue({ opened: false, reason: "Couldn't open the record." });
    renderPane(resolved(MATTER));

    fireEvent.click(screen.getByTestId('saved-bar-open-filed-record'));
    expect(screen.getByTestId('saved-bar-open-filed-record-error')).toHaveTextContent("Couldn't open the record.");
  });
});

describe('entityIcon — the one entity-icon map (ADR-025)', () => {
  it('maps every type, by friendly name or logical name, to the icon its web resource draws', () => {
    expect(fingerprintOf(entityIcon('Matter'))).toBe(fingerprintOf(<BriefcaseRegular />));
    expect(fingerprintOf(entityIcon('sprk_matter'))).toBe(fingerprintOf(<BriefcaseRegular />));
    expect(fingerprintOf(entityIcon('sprk_project'))).toBe(fingerprintOf(<ClipboardTaskRegular />));
    // Every entry of the map is reachable through the helper by its friendly name.
    for (const type of Object.keys(ENTITY_ICONS)) {
      expect(fingerprintOf(entityIcon(type))).toBe(fingerprintOf(ENTITY_ICONS[type as keyof typeof ENTITY_ICONS]));
    }
  });

  it('gives an unknown or missing type the neutral fallback, never nothing', () => {
    const fallback = fingerprintOf(<OpenRegular />);
    expect(fingerprintOf(entityIcon('sprk_somethingnew'))).toBe(fallback);
    expect(fingerprintOf(entityIcon(undefined))).toBe(fallback);
    expect(fingerprintOf(entityIcon(''))).toBe(fallback);
  });
});
