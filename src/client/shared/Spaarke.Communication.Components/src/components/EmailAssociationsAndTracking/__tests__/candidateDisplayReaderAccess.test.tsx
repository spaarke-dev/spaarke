/**
 * candidateDisplayReaderAccess.test.tsx — the Related-to panel's candidate names and numbers.
 *
 * Candidate names are resolved through the reader's own access; provenance tokens are not a source of display values.
 *  - must fire: a provenance document carrying name= / number= / file-name tokens (and a recorded targetName) renders
 *    none of them — whether the reader can read the candidate, cannot, or the read is still pending;
 *  - a candidate the reader can read shows the name and number its own read returned, and the record link;
 *  - a candidate the reader cannot read (the read returns nothing, or fails) shows its record type only: no name, no
 *    number, no link;
 *  - must not fire: the confidence and the match reason still render.
 *
 * Names and ids here are synthetic.
 */
import * as React from 'react';
import { render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { EmailConnectionsReview } from '../EmailConnectionsReview';
import { ConfirmedChip } from '../EmailConnectionsReviewRows';
import { useConnectionsReviewStyles } from '../EmailConnectionsReview.styles';
import type { IResolverWriteContext, PrimaryCandidate } from '../../../logic/connections';

const HOST_ID = 'eeeeeeee-0000-4000-8000-0000000000ff';
const MATTER_ID = 'eeeeeeee-0000-4000-8000-000000000001';
const CONTACT_ID = 'eeeeeeee-0000-4000-8000-000000000002';
const DOCUMENT_ID = 'eeeeeeee-0000-4000-8000-0000000000d1';

const TOKEN_NAME = 'Token Matter Name';
const TOKEN_NUMBER = 'TOK-000777';
const TOKEN_CONTACT = 'Token Contact Name';
const FILE_NAME = 'Token Exhibit.pdf';
const RECORDED_NAME = 'Recorded Target Name';
const TOKEN_VALUES = [TOKEN_NAME, TOKEN_NUMBER, TOKEN_CONTACT, FILE_NAME, RECORDED_NAME];

const PROVENANCE = JSON.stringify({
  version: 1,
  direction: 'Incoming',
  decision: {
    status: 'Suggested',
    autoFiled: false,
    killSwitchEnabled: false,
    autoFileThreshold: 0.85,
    topDeterministicConfidence: 0.9,
    topConfidence: 0.9,
    aiInvolved: false,
    reason: '',
  },
  rungsFired: [],
  candidates: [
    {
      field: 'sprk_regardingmatter',
      targetEntity: 'sprk_matter',
      targetId: MATTER_ID,
      targetName: RECORDED_NAME,
      reinforcedConfidence: 0.9,
      deterministicConfidence: 0.9,
      written: false,
      conflict: false,
      contributors: [
        {
          rung: 'RecordNameMatch',
          confidence: 0.9,
          provenance: `record-name-match:sprk_matter:where=subject:matched=name:name="${TOKEN_NAME}":number="${TOKEN_NUMBER}":reason="name in subject"`,
        },
        {
          rung: 'DocumentAssociation',
          confidence: 0.8,
          provenance: `attachment-document:document=${DOCUMENT_ID}:name="${FILE_NAME}":link=sprk_matter:target=sprk_matter`,
        },
      ],
    },
    {
      field: 'sprk_regardingperson',
      targetEntity: 'contact',
      targetId: CONTACT_ID,
      reinforcedConfidence: 0.75,
      deterministicConfidence: 0.6,
      written: false,
      conflict: false,
      contributors: [
        {
          rung: 'ContactNameMatch',
          confidence: 0.75,
          provenance: `contact-name-match:where=body:matched=fullname:name="${TOKEN_CONTACT}":reason="name in body"`,
        },
      ],
    },
  ],
  signals: [],
});

type ReadRecords = (entity: string, query: string) => Promise<{ entities: Record<string, unknown>[] }>;

/** A host webApi whose record reads are `read`; the catalog names `test_name` / `test_number` for every table. */
function writeContext(read: ReadRecords): IResolverWriteContext {
  return {
    webApi: {
      updateRecord: jest.fn().mockResolvedValue({}),
      retrieveMultipleRecords: jest.fn((entity: string, query: string) =>
        entity === 'sprk_recordtype_ref'
          ? Promise.resolve({
              entities: [{ sprk_recorddisplaynamefield: 'test_name', sprk_regardingrecordnumberfield: 'test_number' }],
            })
          : read(entity, query)
      ),
    } as unknown as IResolverWriteContext['webApi'],
    hostEntity: 'sprk_communication',
    hostRecordId: HOST_ID,
    refileThroughBff: jest.fn().mockResolvedValue(undefined),
  };
}

/** Only the matter is readable, under its own (current) name and number. */
const readMatterOnly: ReadRecords = async (entity, query) =>
  entity === 'sprk_matter' && query.includes(MATTER_ID)
    ? { entities: [{ sprk_matterid: MATTER_ID, test_name: 'Readable Matter', test_number: 'MAT-READ-1' }] }
    : { entities: [] };

const readNothing: ReadRecords = async () => ({ entities: [] });
const readFails: ReadRecords = async () => {
  throw new Error('403 Forbidden');
};

function renderPanel(read: ReadRecords, variant: 'default' | 'reconcile' = 'default') {
  return render(
    <FluentProvider theme={webLightTheme}>
      <EmailConnectionsReview
        communicationId={HOST_ID}
        associationStatus={100000003}
        associationProvenanceJson={PROVENANCE}
        filedAssociations={[]}
        writeContext={writeContext(read)}
        variant={variant}
      />
    </FluentProvider>
  );
}

async function settled(): Promise<void> {
  await waitFor(() => expect(screen.queryAllByTestId('candidate-display-loading')).toHaveLength(0));
}

/** No token value anywhere in the rendered markup (text, titles and aria-labels alike). */
function expectNoTokenValue(): void {
  const html = document.body.innerHTML;
  for (const t of TOKEN_VALUES) expect(html).not.toContain(t);
}

beforeEach(() => {
  jest.spyOn(console, 'warn').mockImplementation(() => undefined);
});
afterEach(() => jest.restoreAllMocks());

describe.each([['default'], ['reconcile']] as const)('%s variant', variant => {
  it('must fire: no name=/number=/file-name token or recorded name renders when the reader can read nothing', async () => {
    renderPanel(readNothing, variant);
    await settled();

    expectNoTokenValue();
    expect(screen.queryAllByRole('link')).toHaveLength(0);
  });

  it('must fire: no token value renders while the reader-access read is still pending', async () => {
    renderPanel(() => new Promise(() => undefined), variant);

    expect(await screen.findAllByTestId('candidate-display-loading')).not.toHaveLength(0);
    expectNoTokenValue();
    expect(screen.queryAllByRole('link')).toHaveLength(0);
  });

  it('a readable candidate shows the name and number its own read returned, with the record link', async () => {
    renderPanel(readMatterOnly, variant);
    await settled();

    expect(screen.getAllByText(/Readable Matter/).length).toBeGreaterThan(0);
    const link = screen.getByRole('link', { name: /MAT-READ-1/ });
    expect(link.getAttribute('href')).toContain(`id=${MATTER_ID}`);
    expectNoTokenValue();
  });

  it('an unreadable candidate (its read returns nothing) shows only its type: no name, number or link', async () => {
    renderPanel(readMatterOnly, variant);
    await settled();

    // The contact is not readable: the only link is the matter's.
    expect(screen.getAllByRole('link')).toHaveLength(1);
    expect(screen.getAllByText(/^Contact( · 75% match)?$/).length).toBeGreaterThan(0);
    expect(document.body.innerHTML).not.toContain(CONTACT_ID);
  });

  it('a failed read leaves every candidate type-only', async () => {
    renderPanel(readFails, variant);
    await settled();

    expectNoTokenValue();
    expect(screen.queryAllByRole('link')).toHaveLength(0);
    expect(screen.queryByText(/Readable Matter/)).toBeNull();
  });

  it('must not fire: the confidence and the match reason still render', async () => {
    renderPanel(readNothing, variant);
    await settled();

    expect(screen.getByText(/90%/)).toBeTruthy();
    expect(screen.getByText(/75%/)).toBeTruthy();
    expect(screen.getByText('Matched name in subject line')).toBeTruthy();
    expect(screen.getByText('Matched contact name')).toBeTruthy();
  });
});

describe('default variant: an unreadable card is titled by its record type', () => {
  it('the card radio reads "Matter" / "Contact", never a name', async () => {
    renderPanel(readNothing);
    await settled();

    expect(screen.getByRole('radio', { name: 'Matter' })).toBeTruthy();
    expect(screen.getByRole('radio', { name: 'Contact' })).toBeTruthy();
  });
});

describe('ConfirmedChip: a primary whose values are withheld shows its type only', () => {
  function Chip({ primary }: { primary: PrimaryCandidate }): React.ReactElement {
    const s = useConnectionsReviewStyles();
    return (
      <ConfirmedChip primary={primary} busy={false} readOnly={false} onOpen={jest.fn()} onRemove={jest.fn()} s={s} />
    );
  }

  it('unreadable: "Matter" with no value and no open button', () => {
    render(
      <FluentProvider theme={webLightTheme}>
        <Chip
          primary={{
            entity: 'sprk_matter',
            targetId: MATTER_ID,
            targetName: MATTER_ID,
            recordNumber: 'MAT-HIDDEN',
            confidence: 1,
            access: 'unreadable',
          }}
        />
      </FluentProvider>
    );

    const chip = screen.getByTestId('association-confirmed');
    expect(within(chip).getByText('Matter')).toBeTruthy();
    expect(chip.innerHTML).not.toContain('MAT-HIDDEN');
    expect(chip.innerHTML).not.toContain(MATTER_ID);
    expect(
      within(chip)
        .getAllByRole('button')
        .map(b => b.getAttribute('aria-label'))
    ).toEqual(['Remove']);
  });

  it('written: keeps the written regarding number and its open button (unchanged)', () => {
    render(
      <FluentProvider theme={webLightTheme}>
        <Chip
          primary={{
            entity: 'sprk_matter',
            targetId: MATTER_ID,
            targetName: 'Written Matter',
            recordNumber: 'MAT-WRITTEN',
            confidence: 1,
            access: 'written',
          }}
        />
      </FluentProvider>
    );

    const open = screen.getByRole('button', { name: 'MAT-WRITTEN' });
    expect(open.getAttribute('title')).toBe('Open Matter · Written Matter · MAT-WRITTEN');
  });
});
