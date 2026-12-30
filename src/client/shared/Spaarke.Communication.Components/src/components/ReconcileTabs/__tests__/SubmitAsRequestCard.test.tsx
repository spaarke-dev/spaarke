/**
 * SubmitAsRequestCard.test.tsx — the "Submit as request" card (intake-pipeline-r1 task 041). The fetch is the only
 * fake; it rejects with the real `ApiError`/`AuthError` that `authenticatedFetch` throws on a non-2xx answer.
 */
import * as React from 'react';
import { render, screen, fireEvent, waitFor, act, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ApiError, AuthError } from '@spaarke/auth';
import { SubmitAsRequestCard } from '../SubmitAsRequestCard';

const EMAIL_A = 'aaaaaaaa-0000-0000-0000-000000000001';
const EMAIL_B = 'bbbbbbbb-0000-0000-0000-000000000002';
const HEADING = 'This email looks like a request for legal review.';
const TRY_AGAIN = 'This could not be completed right now. Try again.';
const REPLY = 'You reply to the sender yourself; Spaarke sends no email.';
const COPIES = `Accepting creates a request and copies these files to it. Your team can open it. ${REPLY}`;
const NOT_STORED = 'This email cannot be submitted until its files are stored in Spaarke.';
const TOO_MANY = 'This email cannot be submitted: it has more than 20 stored files, and at most 20 can be submitted.';
const CLOSED = 'This suggestion is no longer open.';

function item(overrides: Record<string, unknown> = {}) {
  return {
    communicationId: EMAIL_A,
    kind: 'submit-as-request',
    reviewLogId: 'rl-a',
    attachmentNames: ['contract.docx', 'terms.pdf'],
    attachmentCount: 2,
    requestExists: false,
    ...overrides,
  };
}

const ok = (body: unknown) => Promise.resolve({ ok: true, status: 200, json: async () => body } as never);
const feed = (...items: unknown[]) => ok({ items, count: items.length });

function deferred<T = unknown>() {
  let resolve!: (value: T) => void;
  let reject!: (reason: unknown) => void;
  const promise = new Promise<T>((yes, no) => {
    resolve = yes;
    reject = no;
  });
  return { promise, resolve, reject };
}

/** A fetch whose reads answer with `items` and whose POSTs answer with `post()`. */
function fetchWith(items: unknown[], post: () => Promise<unknown> = () => ok({})) {
  return jest.fn((_url: string, init?: RequestInit) => (init?.method === 'POST' ? post() : feed(...items)) as never);
}

const tree = (fetch: jest.Mock, communicationId = EMAIL_A) => (
  <FluentProvider theme={webLightTheme}>
    <SubmitAsRequestCard communicationId={communicationId} authenticatedFetch={fetch} />
  </FluentProvider>
);

const posts = (fetch: jest.Mock) => fetch.mock.calls.filter(c => (c[1] as RequestInit | undefined)?.method === 'POST');
const card = () => screen.findByTestId('submit-as-request-card');
const accept = () => screen.getByRole('button', { name: 'Accept' });
const dismiss = () => screen.getByRole('button', { name: 'Dismiss' });
const settle = () => act(async () => void (await new Promise(r => setTimeout(r, 0))));
const names = (count: number) => Array.from({ length: count }, (_, i) => `file-${i + 1}.pdf`);

const apiError = (status: number, detail: string, code?: string) =>
  new ApiError(detail, status, { title: 'x', status, detail, extensions: { code } });

describe('SubmitAsRequestCard', () => {
  it('reads the feed of the one email and lists the files before the click', async () => {
    const fetch = fetchWith([item()]);
    render(tree(fetch, `{${EMAIL_A.toUpperCase()}}`));

    const region = await screen.findByRole('region', { name: HEADING });
    expect(fetch).toHaveBeenCalledWith(`/communications/queue-feed?communicationId=${EMAIL_A}`);
    const files = within(region).getByRole('list', { name: 'Files stored in Spaarke' });
    expect(
      within(files)
        .getAllByRole('listitem')
        .map(li => li.textContent)
    ).toEqual(['contract.docx', 'terms.pdf']);
    expect(region).toHaveTextContent(COPIES);
    expect(region).toHaveTextContent('Dismiss removes this suggestion for everyone who can see the email.');
    expect(region).not.toHaveTextContent('are stored in Spaarke; the others');
    expect(region).not.toHaveTextContent('already exists');
    expect(region).not.toHaveTextContent('cannot tell');
    expect(posts(fetch)).toHaveLength(0);
  });

  it.each([
    ['there is no suggestion', [] as unknown[]],
    ['the items are of other kinds', [item({ kind: 'pending-proposal' })]],
    ['the suggestion is of another email', [item({ communicationId: EMAIL_B })]],
  ])('shows no card when %s', async (_why, items) => {
    const fetch = fetchWith(items);
    render(tree(fetch));
    await settle();
    expect(fetch).toHaveBeenCalledTimes(1);
    expect(screen.queryByTestId('submit-as-request-card')).not.toBeInTheDocument();
  });

  it('shows no card when the read fails', async () => {
    const fetch = jest.fn(() => Promise.reject(apiError(503, 'down')));
    render(tree(fetch));
    await settle();
    expect(screen.queryByTestId('submit-as-request-card')).not.toBeInTheDocument();
  });

  it('says so when fewer files are stored than the email came with', async () => {
    render(tree(fetchWith([item({ attachmentCount: 3 })])));
    expect(await card()).toHaveTextContent('2 of 3 files are stored in Spaarke; the others are not submitted.');
  });

  it('says that there are no saved files, and promises no copy', async () => {
    render(tree(fetchWith([item({ attachmentNames: [], attachmentCount: 0 })])));
    const region = await card();
    expect(region).toHaveTextContent('It has no saved files. The request goes to manual triage.');
    expect(region).toHaveTextContent(`Accepting creates a request. Your team can open it. ${REPLY}`);
    expect(region).not.toHaveTextContent('copies');
    expect(region).not.toHaveTextContent('cannot be submitted');
    expect(accept()).toBeInTheDocument();
  });

  it.each([
    ['the email came with 2 files', 2, '0 of 2 files are stored in Spaarke.'],
    ['the number of files is not known', null, 'Spaarke cannot tell how many files the email came with.'],
  ])('offers no Accept when no file is stored and %s', async (_when, attachmentCount, known) => {
    render(tree(fetchWith([item({ attachmentNames: [], attachmentCount })])));
    const region = await card();
    expect(region).toHaveTextContent(known);
    expect(region).toHaveTextContent(NOT_STORED);
    expect(region).not.toHaveTextContent('manual triage');
    expect(region).not.toHaveTextContent('the others are not submitted');
    expect(region).not.toHaveTextContent('Accepting creates');
    expect(screen.queryByRole('button', { name: 'Accept' })).not.toBeInTheDocument();
    expect(dismiss()).toBeInTheDocument();
    expect(region).toHaveTextContent('Dismiss removes this suggestion');
  });

  it('offers no Accept above 20 stored files', async () => {
    render(tree(fetchWith([item({ attachmentNames: names(21), attachmentCount: 21 })])));
    const region = await card();
    expect(region).toHaveTextContent(TOO_MANY);
    expect(region).not.toHaveTextContent('Accepting creates');
    expect(screen.queryByRole('button', { name: 'Accept' })).not.toBeInTheDocument();
    expect(dismiss()).toBeInTheDocument();
  });

  it.each([
    ['20 files are stored', names(20), 20],
    ['only some of the files are stored', names(2), 3],
    ['only some of more than 20 files are stored', names(20), 25],
    ['the list of files could not be read', null, 2],
  ])('offers Accept when %s', async (_when, attachmentNames, attachmentCount) => {
    render(tree(fetchWith([item({ attachmentNames, attachmentCount })])));
    const region = await card();
    expect(accept()).toBeInTheDocument();
    expect(region).toHaveTextContent(COPIES);
    expect(region).not.toHaveTextContent('cannot be submitted');
  });

  it.each([
    ['some of the files are stored', ['contract.docx'], 2, '1 of 2 files are stored in Spaarke.'],
    ['the count is 0', [], 0, 'It has no saved files.'],
    ['the list of files could not be read', null, null, 'The list of files could not be read.'],
  ])('offers no Accept when a file is not stored and %s', async (_when, attachmentNames, attachmentCount, known) => {
    render(tree(fetchWith([item({ hasUnstoredAttachment: true, attachmentNames, attachmentCount })])));
    const region = await card();
    expect(region).toHaveTextContent(known);
    expect(region).toHaveTextContent(NOT_STORED);
    expect(region).not.toHaveTextContent('manual triage');
    expect(region).not.toHaveTextContent('the others are not submitted');
    expect(region).not.toHaveTextContent('Accepting creates');
    expect(screen.queryByRole('button', { name: 'Accept' })).not.toBeInTheDocument();
    expect(dismiss()).toBeInTheDocument();
  });

  it.each([
    ['false', false],
    ['null', null],
    ['absent', undefined],
  ])('offers Accept when hasUnstoredAttachment is %s', async (_how, hasUnstoredAttachment) => {
    render(tree(fetchWith([item({ hasUnstoredAttachment })])));
    const region = await card();
    expect(accept()).toBeInTheDocument();
    expect(region).toHaveTextContent(COPIES);
    expect(region).not.toHaveTextContent('cannot be submitted');
  });

  it.each([
    ['no file is stored', [], 2],
    ['the number of files is not known', [], null],
    ['more than 20 files are stored', names(21), 21],
  ])('leaves it to the server when the request exists and %s', async (_when, attachmentNames, attachmentCount) => {
    const hasUnstoredAttachment = true;
    render(tree(fetchWith([item({ requestExists: true, attachmentNames, attachmentCount, hasUnstoredAttachment })])));
    const region = await card();
    expect(accept()).toBeInTheDocument();
    expect(region).toHaveTextContent('Accept completes the submission');
    expect(region).not.toHaveTextContent('cannot be submitted');
  });

  it.each([
    ['null', { attachmentNames: null, attachmentCount: null, requestExists: null }],
    ['absent', { attachmentNames: undefined, attachmentCount: undefined, requestExists: undefined }],
  ])('says what is not known when the three fields are %s', async (_how, fields) => {
    render(tree(fetchWith([item(fields)])));
    const region = await card();
    expect(region).toHaveTextContent('The list of files could not be read.');
    expect(region).not.toHaveTextContent('no saved files');
    expect(region).toHaveTextContent(COPIES);
    expect(region).not.toHaveTextContent('already exists');
    expect(accept()).toBeInTheDocument();
  });

  it('offers only Accept for a suggestion whose request already exists, also one somebody dismissed', async () => {
    render(tree(fetchWith([item({ requestExists: true })])));
    const region = await card();
    expect(region).toHaveTextContent('A request already exists for this email.');
    expect(region).toHaveTextContent(
      `Accept completes the submission and copies any stored file that is not on the request yet. No second request is made. ${REPLY}`
    );
    expect(region).not.toHaveTextContent('Accepting creates a request');
    expect(accept()).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Dismiss' })).not.toBeInTheDocument();
    expect(region).not.toHaveTextContent('Dismiss removes');
  });

  it('promises no copy when the request exists and no file is stored', async () => {
    render(tree(fetchWith([item({ requestExists: true, attachmentNames: [], attachmentCount: 0 })])));
    const region = await card();
    expect(region).toHaveTextContent(`Accept completes the submission. No second request is made. ${REPLY}`);
    expect(region).not.toHaveTextContent('copies');
  });

  it('offers Dismiss once Accept answers that the request has ended', async () => {
    const ended = 'The request of this email has ended. Dismiss the suggestion.';
    const fetch = jest.fn((url: string, init?: RequestInit) => {
      if (url.endsWith('/apply')) return Promise.reject(apiError(409, ended, 'INTAKE_REQUEST_ENDED')) as never;
      return (init?.method === 'POST' ? ok({}) : feed(item({ requestExists: true }))) as never;
    });
    render(tree(fetch));
    await card();

    fireEvent.click(accept());
    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent(ended));
    expect(screen.getByTestId('submit-as-request-card')).toHaveTextContent('Dismiss removes this suggestion');
    fireEvent.click(dismiss());

    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Suggestion dismissed'));
  });

  it('keeps Dismiss away after another refusal of Accept on an existing request', async () => {
    const detail = 'You cannot submit this email as a request.';
    render(
      tree(fetchWith([item({ requestExists: true })], () => Promise.reject(apiError(403, detail, 'INTAKE_FORBIDDEN'))))
    );
    await card();

    fireEvent.click(accept());

    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent(detail));
    expect(screen.queryByRole('button', { name: 'Dismiss' })).not.toBeInTheDocument();
  });

  it('Accept: busy on both buttons, nothing claimed before the answer, then "Submitted as a request"', async () => {
    const answer = deferred();
    const fetch = fetchWith([item()], () => answer.promise);
    render(tree(fetch));
    await card();

    accept().focus();
    fireEvent.click(accept());

    expect(accept()).toHaveAttribute('aria-disabled', 'true');
    expect(dismiss()).toHaveAttribute('aria-disabled', 'true');
    expect(accept()).toHaveFocus();
    expect(screen.getByRole('status')).toHaveTextContent('Submitting…');
    expect(screen.queryByText('Submitted as a request')).not.toBeInTheDocument();
    fireEvent.click(accept());
    fireEvent.click(dismiss());
    expect(posts(fetch)).toHaveLength(1);
    const [url, init] = posts(fetch)[0] as [string, RequestInit];
    expect(url).toBe('/communications/proposals/rl-a/apply');
    expect(JSON.parse(init.body as string)).toEqual({});

    await act(async () => answer.resolve({ ok: true, status: 200, json: async () => ({}) }));

    expect(screen.getByRole('status')).toHaveTextContent('Submitted as a request');
    expect(screen.getByRole('status')).toHaveFocus();
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it('Dismiss: posts the dismissal and says so', async () => {
    const fetch = fetchWith([item()]);
    render(tree(fetch));
    await card();

    fireEvent.click(dismiss());

    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Suggestion dismissed'));
    expect(posts(fetch).map(c => c[0])).toEqual(['/communications/proposals/rl-a/dismiss']);
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it.each(['Accept', 'Dismiss'])('%s answered "already submitted" ends as submitted, not as an error', async button => {
    const fetch = fetchWith([item()], () =>
      Promise.reject(apiError(409, 'This email has already been submitted as a request.', 'INTAKE_ALREADY_SUBMITTED'))
    );
    render(tree(fetch));
    await card();

    fireEvent.click(screen.getByRole('button', { name: button }));

    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent(/^Submitted as a request$/));
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it.each([
    [403, 'INTAKE_FORBIDDEN', 'You cannot submit this email as a request.'],
    [409, 'INTAKE_EMAIL_REFUSED', 'This email cannot be submitted as a request.'],
    [422, 'INTAKE_CONTAINER_REFUSED', 'No storage is set up for your business unit.'],
    [503, 'INTAKE_DISABLED', 'Submitting requests is turned off. Nothing was submitted.'],
    [500, 'AUDIT_WRITE_FAILED', 'The request was submitted, but the decision could not be recorded.'],
    [500, 'INTAKE_OWNER_UNRESOLVED', 'The owning team could not be determined.'],
  ])("shows the server's words for a %i %s and keeps the buttons", async (status, code, detail) => {
    render(tree(fetchWith([item()], () => Promise.reject(apiError(status, detail, code)))));
    await card();

    fireEvent.click(accept());

    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent(detail));
    expect(accept()).not.toHaveAttribute('aria-disabled');
    expect(dismiss()).not.toHaveAttribute('aria-disabled');
  });

  // The server's own details of these two name an id and a table: neither reaches the person.
  it.each([
    ['Accept', 409, 'PROPOSAL_ALREADY_RESOLVED', 'This proposal is no longer the open pending proposal for its field.'],
    [
      'Dismiss',
      409,
      'PROPOSAL_ALREADY_RESOLVED',
      'This proposal is no longer the open pending proposal for its field.',
    ],
    ['Accept', 404, 'PROPOSAL_NOT_FOUND', 'No sprk_emailreviewlog proposal was found for id 0f3c.'],
    ['Dismiss', 404, 'PROPOSAL_NOT_FOUND', 'No sprk_emailreviewlog proposal was found for id 0f3c.'],
  ])('%s answered %i %s ends the suggestion with a fixed text', async (button, status, code, detail) => {
    render(tree(fetchWith([item()], () => Promise.reject(apiError(status, detail, code)))));
    await card();

    fireEvent.click(screen.getByRole('button', { name: button }));

    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent(CLOSED));
    expect(screen.getByRole('status').textContent).toBe(CLOSED);
    expect(screen.getByTestId('submit-as-request-card')).not.toHaveTextContent(detail);
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it.each([
    ['503', apiError(503, 'internal wording', 'INTAKE_UNAVAILABLE')],
    ['another 500', apiError(500, 'NullReferenceException at line 1', 'internal_error')],
    ['a sign-in failure', new AuthError('Authentication failed', 'auth_exhausted')],
    ['a network fault', new TypeError('Failed to fetch')],
  ])('asks to try again after %s, and the next attempt can succeed', async (_what, fault) => {
    let attempts = 0;
    const fetch = fetchWith([item()], () => (attempts++ === 0 ? Promise.reject(fault) : ok({})));
    render(tree(fetch));
    await card();

    fireEvent.click(accept());
    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent(TRY_AGAIN));
    expect(screen.getByRole('status')).not.toHaveTextContent(fault.message);

    fireEvent.click(accept());
    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent(/^Submitted as a request$/));
  });

  it('never shows the slow answer of the previous email on the next one', async () => {
    const slow = deferred();
    const fetch = jest.fn((url: string) =>
      url.endsWith(EMAIL_A)
        ? (slow.promise as never)
        : feed(item({ communicationId: EMAIL_B, attachmentNames: ['b.docx'] }))
    );
    const view = render(tree(fetch));
    view.rerender(tree(fetch, EMAIL_B));
    expect(await card()).toHaveTextContent('b.docx');

    await act(async () => slow.resolve({ ok: true, status: 200, json: async () => ({ items: [item()] }) }));
    await settle();

    expect(screen.getByTestId('submit-as-request-card')).toHaveTextContent('b.docx');
    expect(screen.queryByText('contract.docx')).not.toBeInTheDocument();
  });

  it("never shows the previous email's decision on the next one, nor acts on it", async () => {
    const answer = deferred();
    const fetch = jest.fn((url: string, init?: RequestInit) => {
      if (init?.method === 'POST') return (url.includes('rl-a') ? answer.promise : ok({})) as never;
      return url.endsWith(EMAIL_A) ? feed(item()) : feed(item({ communicationId: EMAIL_B, reviewLogId: 'rl-b' }));
    });
    const view = render(tree(fetch));
    await card();
    fireEvent.click(accept());

    view.rerender(tree(fetch, EMAIL_B));
    await card();
    await act(async () => answer.resolve({ ok: true, status: 200, json: async () => ({}) }));

    expect(screen.queryByText('Submitted as a request')).not.toBeInTheDocument();
    expect(accept()).not.toHaveAttribute('aria-disabled');
    fireEvent.click(dismiss());
    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Suggestion dismissed'));
    expect(posts(fetch).map(c => c[0])).toEqual([
      '/communications/proposals/rl-a/apply',
      '/communications/proposals/rl-b/dismiss',
    ]);
  });

  it('reads once per opened email, also when the host passes a new fetch function on each render', async () => {
    const calls = fetchWith([item()]);
    const wrapped = () => ((url: string, init?: RequestInit) => calls(url, init)) as unknown as jest.Mock;
    const view = render(tree(wrapped()));
    await card();
    fireEvent.click(accept());
    view.rerender(tree(wrapped()));
    await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('Submitted as a request'));
    view.rerender(tree(wrapped()));
    await settle();

    expect(calls.mock.calls.filter(c => c[1]?.method !== 'POST')).toHaveLength(1);
    expect(screen.getByRole('status')).toHaveTextContent('Submitted as a request');
  });
});
