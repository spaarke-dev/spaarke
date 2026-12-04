/**
 * candidateCardRecordLink.test.tsx — spaarkeai-word-add-in-r1 task 153.
 *
 * Owner, 2026-12-04: "the number should be linked to open the record which should open in another tab". On a Related-to
 * candidate card the record NUMBER is a link that opens the record in a new tab; following it never selects, confirms or
 * undoes the card. A card with no number, an invalid table name or a non-GUID id shows plain text.
 *
 * Names and ids here are synthetic.
 */
import * as React from 'react';
import { render, screen, fireEvent } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { CandidateCard, ConfirmedChip } from '../EmailConnectionsReviewRows';
import { useConnectionsReviewStyles } from '../EmailConnectionsReview.styles';
import type { PrimaryCandidate } from '../../../logic/connections';

const MATTER_ID = 'bbbbbbbb-0000-4000-8000-000000000153';
const NUMBER = 'MAT-000153';
const NAME = 'Northwind v Contoso';

function candidate(extra: Partial<PrimaryCandidate> = {}): PrimaryCandidate {
  return {
    entity: 'sprk_matter',
    targetId: MATTER_ID,
    targetName: NAME,
    recordNumber: NUMBER,
    confidence: 0.9,
    matchReason: 'Name in subject',
    ...extra,
  };
}

type CardProps = Omit<React.ComponentProps<typeof CandidateCard>, 's'>;

function Card(props: CardProps): React.ReactElement {
  const s = useConnectionsReviewStyles();
  return <CandidateCard {...props} s={s} />;
}

function renderCard(overrides: Partial<CardProps> = {}) {
  const handlers = { onSelect: jest.fn(), onConfirm: jest.fn(), onUndo: jest.fn() };
  render(
    <FluentProvider theme={webLightTheme}>
      <Card
        candidate={candidate()}
        selected={false}
        tone="select"
        showConfirm={false}
        busy={false}
        readOnly={false}
        {...handlers}
        {...overrides}
      />
    </FluentProvider>
  );
  return handlers;
}

function numberLink(): HTMLAnchorElement {
  return screen.getByRole('link', { name: new RegExp(NUMBER) }) as HTMLAnchorElement;
}

afterEach(() => {
  delete (window as unknown as { Xrm?: unknown }).Xrm;
  window.history.replaceState({}, '', '/');
});

describe.each([
  ['default (2-line) card', false],
  ['compact (reconcile) card', true],
])('%s: the record number opens the record in a new tab (task 153)', (_label, compact) => {
  it('renders the number as a link to the record, opening in a new tab', () => {
    renderCard({ compact });

    const link = numberLink();
    expect(link.textContent).toBe(NUMBER);
    expect(link.getAttribute('target')).toBe('_blank');
    expect(link.getAttribute('rel')).toEqual(expect.stringContaining('noopener'));
    const href = link.getAttribute('href') ?? '';
    expect(href).toContain('pagetype=entityrecord');
    expect(href).toContain('etn=sprk_matter');
    expect(href).toContain(`id=${MATTER_ID}`);
    // The name is still shown beside the number, outside the link.
    expect(screen.getByText(new RegExp(NAME))).toBeTruthy();
  });

  it('clicking the link does not select, confirm or undo the card', () => {
    const h = renderCard({ compact, tone: 'primary', selected: true, showConfirm: true });

    fireEvent.click(numberLink());

    expect(h.onSelect).not.toHaveBeenCalled();
    expect(h.onConfirm).not.toHaveBeenCalled();
    expect(h.onUndo).not.toHaveBeenCalled();
  });

  it('Enter or Space on the link does not select the card', () => {
    const h = renderCard({ compact });

    fireEvent.keyDown(numberLink(), { key: 'Enter' });
    fireEvent.keyDown(numberLink(), { key: ' ' });

    expect(h.onSelect).not.toHaveBeenCalled();
  });

  it('a read-only card still links the number', () => {
    renderCard({ compact, readOnly: true });

    expect(numberLink().getAttribute('target')).toBe('_blank');
  });

  it('a card with no record number has no link', () => {
    renderCard({ compact, candidate: candidate({ recordNumber: undefined }) });

    expect(screen.queryByRole('link')).toBeNull();
  });

  it('an invalid table name gives plain text, no link', () => {
    renderCard({ compact, candidate: candidate({ entity: 'sprk_matter&etn=x' }) });

    expect(screen.queryByRole('link')).toBeNull();
    expect(screen.getByText(new RegExp(NUMBER))).toBeTruthy();
  });

  it('a non-GUID id gives plain text, no link', () => {
    renderCard({ compact, candidate: candidate({ targetId: 'not-a-guid' }) });

    expect(screen.queryByRole('link')).toBeNull();
  });

  it('with an Xrm context the link is absolute and keeps the current app', () => {
    (window as unknown as { Xrm: unknown }).Xrm = {
      Utility: { getGlobalContext: () => ({ getClientUrl: () => 'https://org.crm.dynamics.com' }) },
    };
    window.history.replaceState({}, '', '/main.aspx?appid=11111111-2222-4333-8444-555555555555');

    renderCard({ compact });

    const href = numberLink().getAttribute('href') ?? '';
    expect(href.startsWith('https://org.crm.dynamics.com/main.aspx?')).toBe(true);
    expect(href).toContain('appid=11111111-2222-4333-8444-555555555555');
    expect(href).toContain(`id=${MATTER_ID}`);
  });
});

describe('the selection itself is unchanged (task 153)', () => {
  it('clicking the card outside the number still selects it', () => {
    const h = renderCard();

    fireEvent.click(screen.getByRole('radio'));

    expect(h.onSelect).toHaveBeenCalledTimes(1);
  });

  it('the compact card Confirm button still confirms', () => {
    const h = renderCard({ compact: true });

    fireEvent.click(screen.getByRole('button', { name: /confirm/i }));

    expect(h.onConfirm).toHaveBeenCalledTimes(1);
  });

  it('the confirmed chip keeps its own open callback (a button, not a new-tab link)', () => {
    const onOpen = jest.fn();
    function Chip(): React.ReactElement {
      const s = useConnectionsReviewStyles();
      return (
        <ConfirmedChip primary={candidate()} busy={false} readOnly={false} onOpen={onOpen} onRemove={jest.fn()} s={s} />
      );
    }
    render(
      <FluentProvider theme={webLightTheme}>
        <Chip />
      </FluentProvider>
    );

    expect(screen.queryByRole('link')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: new RegExp(NUMBER) }));
    expect(onOpen).toHaveBeenCalledTimes(1);
  });
});
