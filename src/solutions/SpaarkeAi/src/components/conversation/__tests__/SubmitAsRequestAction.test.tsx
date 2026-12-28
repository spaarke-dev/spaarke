/**
 * SubmitAsRequestAction.test.tsx — spaarke-intake-pipeline-r1 task 022 (FR-14) component tests.
 *
 * The action runs over a fake `authenticatedFetch` (the module boundary): a 2xx resolves with the body, every
 * failure THROWS an `ApiError` carrying the ProblemDetails, exactly as the real one does. Verifies:
 *   1. Submit and the action are disabled while a request is in flight, and one click is one request.
 *   2. One idempotency key per click, reused when that click is retried after a transient failure, new for the next click.
 *   3. The success MessageBar names the request and links to it.
 *   4. An error MessageBar per route error code, and a refusal a retry would repeat starts a new click.
 *   5. A 503 INTAKE_DISABLED replaces the action with a warning for the session.
 *   5b. After INTAKE_CONTAINER_REFUSED / INTAKE_OWNER_UNRESOLVED the same key is kept (a retry resumes the request).
 *   5c. selectSubmitTarget offers the action only for the current session's chat upload.
 *   6. The body carries the session and file ids and the chosen type, and never the file name.
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ApiError } from '@spaarke/auth';
import type { AuthenticatedFetchFn, OkResponse } from '@spaarke/auth';

import {
  INTAKE_ERROR_FALLBACK,
  INTAKE_ERROR_MESSAGES,
  SubmitAsRequestAction,
  selectSubmitTarget,
  type ChatUploadedFile,
} from '../SubmitAsRequestAction';
import { INTAKE_ERROR, NDA_REQUEST_TYPE } from '../../../services/intakeSubmitService';
import { installLayout, uninstallLayout } from '../../../__tests__/helpers/jsdomLayout';

const REQUEST_ID = '7a1c0000-0000-4000-8000-0000000000c1';
const FILE_NAME = 'Acme NDA.docx';
const FILE_ID = '7a1c0000-0000-4000-8000-0000000000f1';

let sessionCounter = 0;
/** A session id per test: the "door off" memory is per session and must not leak between tests. */
function nextSession(): string {
  sessionCounter += 1;
  return `7a1c0000-0000-4000-8000-${String(sessionCounter).padStart(12, '0')}`;
}

function accepted(status: 200 | 201 = 201, requestNumber: string | null = 'SR-0099'): OkResponse {
  return {
    ok: true,
    status,
    json: async () => ({ requestId: REQUEST_ID, documentId: 'd-1', runId: 'r-1', requestNumber }),
  } as unknown as OkResponse;
}

function refused(status: number, errorCode: string): ApiError {
  return new ApiError(`refused ${errorCode}`, status, { status, errorCode } as never);
}

type FetchMock = jest.MockedFunction<AuthenticatedFetchFn>;

function renderAction(
  fetchMock: FetchMock,
  sessionId: string | null = nextSession(),
  sessionFileId: string | null = FILE_ID,
  fileName: string | null = FILE_NAME,
) {
  const view = (id: string | null) => (
    <FluentProvider theme={webLightTheme}>
      <SubmitAsRequestAction
        authenticatedFetch={fetchMock}
        bffBaseUrl="https://bff.test"
        sessionId={id}
        sessionFileId={sessionFileId}
        fileName={fileName}
      />
    </FluentProvider>
  );
  const result = render(view(sessionId));
  return { ...result, rerenderWith: (id: string | null) => result.rerender(view(id)) };
}

/**
 * Opens the dialog and waits for what a user (and a screen reader) gets: the dialog in the accessibility tree.
 * The trigger is found with `findByRole` because, after a dialog closes, tabster lifts the page's `aria-hidden` one
 * hidden-update later (up to 250 ms); see `jsdomLayout.ts`.
 */
async function openDialog(user: ReturnType<typeof userEvent.setup>): Promise<void> {
  await user.click(await screen.findByRole('button', { name: /submit as a request/i }));
  await screen.findByRole('dialog', { name: 'Submit for legal review' });
}

const submitButton = () => screen.getByTestId('submit-as-request-submit');

function keyOf(fetchMock: FetchMock, call: number): string {
  const init = fetchMock.mock.calls[call][1] as RequestInit;
  return (init.headers as Record<string, string>)['X-Idempotency-Key'];
}

beforeAll(() => {
  // Fluent v9 MessageBar reflow and Dropdown need ResizeObserver, which jsdom lacks.
  if (typeof globalThis.ResizeObserver === 'undefined') {
    class ResizeObserverStub {
      observe(): void {}
      unobserve(): void {}
      disconnect(): void {}
    }
    (globalThis as { ResizeObserver?: unknown }).ResizeObserver = ResizeObserverStub;
  }
});

describe('SubmitAsRequestAction', () => {
  let fetchMock: FetchMock;

  beforeEach(() => {
    fetchMock = jest.fn() as FetchMock;
    // Without browser geometry the Dialog focuses its own surface, its modalizer never activates, and tabster hides the
    // surface (aria-hidden) 250 ms after it opens: role queries inside it then pass only on a fast machine.
    installLayout();
  });

  afterEach(() => {
    uninstallLayout();
  });

  it('renders nothing without a session or a file', () => {
    const { container, rerenderWith } = renderAction(fetchMock, null);
    expect(container.querySelector('[data-testid="submit-as-request-action"]')).toBeNull();

    rerenderWith(nextSession());
    expect(screen.getByRole('button', { name: /submit as a request/i })).toBeInTheDocument();
  });

  it('shows the dialog with the file name, the request-type Dropdown defaulting to "NDA review", and Submit / Cancel', async () => {
    const user = userEvent.setup();
    renderAction(fetchMock);

    await openDialog(user);

    expect(screen.getByTestId('submit-as-request-file')).toHaveTextContent(FILE_NAME);
    expect(screen.getByRole('combobox')).toHaveValue('NDA review');
    expect(screen.getByRole('button', { name: 'Submit' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'Cancel' })).toBeEnabled();
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('disables Submit and the action while a request is in flight, and sends one request for one click', async () => {
    const user = userEvent.setup();
    let release: (r: OkResponse) => void = () => undefined;
    fetchMock.mockImplementation(() => new Promise<OkResponse>(resolve => { release = resolve; }));
    renderAction(fetchMock);

    await openDialog(user);
    await user.click(submitButton());

    await waitFor(() => expect(submitButton()).toBeDisabled());
    expect(screen.getByTestId('submit-as-request-cancel')).toBeDisabled();
    await user.click(submitButton()); // a second press while in flight does nothing
    expect(fetchMock).toHaveBeenCalledTimes(1);

    release(accepted());
    expect(await screen.findByTestId('submit-as-request-success')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it('posts the session and file ids to /api/intake/requests with one X-Idempotency-Key, and never the file name', async () => {
    const user = userEvent.setup();
    fetchMock.mockResolvedValue(accepted());
    const session = nextSession();
    renderAction(fetchMock, session);

    await openDialog(user);
    await user.click(submitButton());
    await screen.findByTestId('submit-as-request-success');

    const [url, init] = fetchMock.mock.calls[0];
    expect(url).toBe('https://bff.test/api/intake/requests');
    expect((init as RequestInit).method).toBe('POST');
    const body = JSON.parse((init as RequestInit).body as string);
    expect(body).toEqual({ sessionId: session, sessionFileId: FILE_ID, requestType: NDA_REQUEST_TYPE });
    expect(JSON.stringify(init)).not.toContain(FILE_NAME);
    expect(keyOf(fetchMock, 0)).toMatch(/^[0-9a-f-]{36}$/);
  });

  it('lists "NDA review" first and "Let Spaarke classify" second', async () => {
    const user = userEvent.setup();
    renderAction(fetchMock);

    await openDialog(user);
    fireEvent.click(screen.getByRole('combobox'));

    expect((await screen.findAllByRole('option')).map(o => o.textContent)).toEqual(['NDA review', 'Let Spaarke classify']);
  });

  it('sends no request type (null: the run classifies) when "Let Spaarke classify" is chosen', async () => {
    const user = userEvent.setup();
    fetchMock.mockResolvedValue(accepted());
    renderAction(fetchMock);

    await openDialog(user);
    fireEvent.click(screen.getByRole('combobox'));
    fireEvent.click(await screen.findByRole('option', { name: 'Let Spaarke classify' }));
    expect(screen.getByRole('combobox')).toHaveValue('Let Spaarke classify');
    await user.click(submitButton());
    await screen.findByTestId('submit-as-request-success');

    expect(JSON.parse((fetchMock.mock.calls[0][1] as RequestInit).body as string)).not.toHaveProperty('requestType');
  });

  it('preselects "Let Spaarke classify" for a file that is not a .docx, disables "NDA review", and sends no request type', async () => {
    const user = userEvent.setup();
    fetchMock.mockResolvedValue(accepted());
    renderAction(fetchMock, nextSession(), FILE_ID, 'Acme NDA.pdf');

    await openDialog(user);
    expect(screen.getByRole('combobox')).toHaveValue('Let Spaarke classify');
    fireEvent.click(screen.getByRole('combobox'));
    const nda = await screen.findByRole('option', { name: 'NDA review' });
    expect(nda).toHaveAttribute('aria-disabled', 'true');
    fireEvent.click(nda);
    expect(screen.getByRole('combobox')).toHaveValue('Let Spaarke classify');

    await user.click(submitButton());
    await screen.findByTestId('submit-as-request-success');
    expect(JSON.parse((fetchMock.mock.calls[0][1] as RequestInit).body as string)).not.toHaveProperty('requestType');
  });

  it('keeps "NDA review" preselected and enabled for a .docx file, whatever the case of its extension', async () => {
    const user = userEvent.setup();
    renderAction(fetchMock, nextSession(), FILE_ID, 'ACME NDA.DOCX');

    await openDialog(user);
    expect(screen.getByRole('combobox')).toHaveValue('NDA review');
    fireEvent.click(screen.getByRole('combobox'));
    expect(await screen.findByRole('option', { name: 'NDA review' })).not.toHaveAttribute('aria-disabled', 'true');
  });

  it('explains a 400 INTAKE_NOT_REVIEWABLE: only Word (.docx) NDAs can be reviewed, choose "Let Spaarke classify"', async () => {
    const user = userEvent.setup();
    fetchMock.mockRejectedValue(refused(400, INTAKE_ERROR.notReviewable));
    renderAction(fetchMock);

    await openDialog(user);
    await user.click(submitButton());

    expect(await screen.findByTestId('submit-as-request-error')).toHaveTextContent(
      "Only Word (.docx) NDAs can be reviewed. Choose 'Let Spaarke classify' to send it to the legal team.",
    );
  });

  it('shows "Request {number} submitted" with a link to the request, and closes the dialog', async () => {
    const user = userEvent.setup();
    fetchMock.mockResolvedValue(accepted(201, 'SR-0099'));
    renderAction(fetchMock);

    await openDialog(user);
    await user.click(submitButton());

    const bar = await screen.findByTestId('submit-as-request-success');
    expect(bar).toHaveTextContent('Request SR-0099 submitted');
    // The bar appears as the dialog closes; tabster lifts the page's aria-hidden one hidden-update later (jsdomLayout.ts).
    const link = await within(bar).findByRole('link', { name: 'Open request' });
    expect(link.getAttribute('href')).toContain('etn=sprk_servicerequest');
    expect(link.getAttribute('href')).toContain(`id=${REQUEST_ID}`);
    expect(screen.queryByText('Submit for legal review')).not.toBeInTheDocument();
  });

  it('shows the success bar without a number when none is assigned yet', async () => {
    const user = userEvent.setup();
    fetchMock.mockResolvedValue(accepted(200, null));
    renderAction(fetchMock);

    await openDialog(user);
    await user.click(submitButton());

    expect(await screen.findByTestId('submit-as-request-success')).toHaveTextContent('Request submitted');
  });

  it('reuses the same key when the same click is retried after a transient failure, and mints a new one for the next click', async () => {
    const user = userEvent.setup();
    fetchMock
      .mockRejectedValueOnce(refused(503, INTAKE_ERROR.unavailable))
      .mockRejectedValueOnce(new TypeError('Failed to fetch'))
      .mockResolvedValueOnce(accepted())
      .mockResolvedValueOnce(accepted(200));
    renderAction(fetchMock);

    await openDialog(user);
    await user.click(submitButton());
    expect(await screen.findByTestId('submit-as-request-error')).toHaveTextContent(INTAKE_ERROR_MESSAGES[INTAKE_ERROR.unavailable]);
    await waitFor(() => expect(submitButton()).toBeEnabled());

    await user.click(submitButton()); // a network fault: no response, so the same key again
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(submitButton()).toBeEnabled());
    await user.click(submitButton());
    await screen.findByTestId('submit-as-request-success');

    expect(fetchMock).toHaveBeenCalledTimes(3);
    expect(keyOf(fetchMock, 1)).toBe(keyOf(fetchMock, 0));
    expect(keyOf(fetchMock, 2)).toBe(keyOf(fetchMock, 0));

    // The next click (the action opened again) is a new click with a new key.
    await openDialog(user);
    await user.click(submitButton());
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(4));
    expect(keyOf(fetchMock, 3)).not.toBe(keyOf(fetchMock, 0));
  });

  it('starts a new click (a new key) after a refusal that a retry would only repeat', async () => {
    const user = userEvent.setup();
    fetchMock.mockRejectedValueOnce(refused(400, INTAKE_ERROR.requestTypeUnsupported)).mockResolvedValueOnce(accepted());
    renderAction(fetchMock);

    await openDialog(user);
    await user.click(submitButton());
    await screen.findByTestId('submit-as-request-error');
    await waitFor(() => expect(submitButton()).toBeEnabled());
    await user.click(submitButton());
    await screen.findByTestId('submit-as-request-success');

    expect(keyOf(fetchMock, 1)).not.toBe(keyOf(fetchMock, 0));
  });

  it.each([
    [INTAKE_ERROR.containerRefused, 422],
    [INTAKE_ERROR.ownerUnresolved, 500],
  ])('keeps the SAME key after %s (the request already exists), also across closing and reopening the dialog, and locks the type', async (code, status) => {
    const user = userEvent.setup();
    fetchMock
      .mockRejectedValueOnce(refused(status, code))
      .mockRejectedValueOnce(refused(status, code))
      .mockResolvedValueOnce(accepted());
    renderAction(fetchMock);

    await openDialog(user);
    await user.click(submitButton());
    await screen.findByTestId('submit-as-request-error');
    await waitFor(() => expect(submitButton()).toBeEnabled());
    expect(screen.getByRole('combobox')).toBeDisabled();

    await user.click(submitButton()); // retried: the same key
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(submitButton()).toBeEnabled());

    await user.click(screen.getByTestId('submit-as-request-cancel')); // closed, reopened: still the same request
    await waitFor(() => expect(screen.queryByText('Submit for legal review')).not.toBeInTheDocument());
    await openDialog(user);
    await user.click(submitButton());
    await screen.findByTestId('submit-as-request-success');

    expect(fetchMock).toHaveBeenCalledTimes(3);
    expect(keyOf(fetchMock, 1)).toBe(keyOf(fetchMock, 0));
    expect(keyOf(fetchMock, 2)).toBe(keyOf(fetchMock, 0));
  });

  it('cancelling the dialog ends the click: the next open uses a new key', async () => {
    const user = userEvent.setup();
    fetchMock.mockRejectedValueOnce(refused(503, INTAKE_ERROR.unavailable)).mockResolvedValueOnce(accepted());
    renderAction(fetchMock);

    await openDialog(user);
    await user.click(submitButton());
    await screen.findByTestId('submit-as-request-error');
    await user.click(screen.getByTestId('submit-as-request-cancel'));
    await waitFor(() => expect(screen.queryByText('Submit for legal review')).not.toBeInTheDocument());

    await openDialog(user);
    await user.click(submitButton());
    await screen.findByTestId('submit-as-request-success');
    expect(keyOf(fetchMock, 1)).not.toBe(keyOf(fetchMock, 0));
  });

  const refusals: Array<[string, number]> = [
    [INTAKE_ERROR.keyRequired, 400],
    [INTAKE_ERROR.requestTypeUnsupported, 400],
    [INTAKE_ERROR.documentNotFound, 404],
    [INTAKE_ERROR.forbidden, 403],
    [INTAKE_ERROR.keyReused, 409],
    [INTAKE_ERROR.containerRefused, 422],
    [INTAKE_ERROR.ownerUnresolved, 500],
    [INTAKE_ERROR.unavailable, 503],
    [INTAKE_ERROR.notReviewable, 400],
  ];

  it.each(refusals)('shows an error MessageBar for %s (HTTP %i), keeps the dialog open and the action visible', async (code, status) => {
    const user = userEvent.setup();
    fetchMock.mockRejectedValue(refused(status, code));
    renderAction(fetchMock);

    await openDialog(user);
    await user.click(submitButton());

    const bar = await screen.findByTestId('submit-as-request-error');
    expect(bar).toHaveTextContent(INTAKE_ERROR_MESSAGES[code]);
    expect(bar.textContent).not.toContain(FILE_NAME);
    expect(screen.queryByTestId('submit-as-request-success')).not.toBeInTheDocument();
    expect(screen.getByText('Submit for legal review')).toBeInTheDocument();
  });

  it('gives every code its own message, and a generic one for an unknown code', async () => {
    const messages = refusals.map(([code]) => INTAKE_ERROR_MESSAGES[code]);
    expect(new Set(messages).size).toBe(messages.length);

    const user = userEvent.setup();
    fetchMock.mockRejectedValue(refused(500, 'SOMETHING_ELSE'));
    renderAction(fetchMock);
    await openDialog(user);
    await user.click(submitButton());
    expect(await screen.findByTestId('submit-as-request-error')).toHaveTextContent(INTAKE_ERROR_FALLBACK);
  });

  it('replaces the action with a warning for the session after a 503 INTAKE_DISABLED, including after it is mounted again', async () => {
    const user = userEvent.setup();
    fetchMock.mockRejectedValue(refused(503, INTAKE_ERROR.disabled));
    const session = nextSession();
    const first = renderAction(fetchMock, session);

    await openDialog(user);
    await user.click(submitButton());

    const warning = await screen.findByTestId('submit-as-request-disabled');
    expect(warning).toHaveTextContent('Submitting requests from the Console is not available right now.');
    expect(screen.queryByRole('button', { name: /submit as a request/i })).not.toBeInTheDocument();
    expect(screen.queryByText('Submit for legal review')).not.toBeInTheDocument();

    first.unmount();
    renderAction(fetchMock, session);
    expect(screen.getByTestId('submit-as-request-disabled')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /submit as a request/i })).not.toBeInTheDocument();

    // Another session is asked again.
    renderAction(fetchMock, nextSession());
    expect(screen.getByRole('button', { name: /submit as a request/i })).toBeInTheDocument();
  });
});

describe('selectSubmitTarget (offers the action only for the current session chat upload)', () => {
  const upload: ChatUploadedFile = { sessionId: 'sess-1', sessionFileId: 'file-1', fileName: 'a.docx' };

  it('returns the chat upload while it belongs to the current session', () => {
    expect(selectSubmitTarget(upload, 'sess-1')).toBe(upload);
  });

  it('returns null with no chat upload (a Compose-opened document is never passed here), or no current session', () => {
    expect(selectSubmitTarget(null, 'sess-1')).toBeNull();
    expect(selectSubmitTarget(upload, null)).toBeNull();
  });

  it('returns null once the current session is another one', () => {
    expect(selectSubmitTarget(upload, 'sess-2')).toBeNull();
  });
});
