/**
 * ReconciliationWorkspaceWidget — host wiring unit tests.
 *
 * The widget mounts the shared `ReconciliationWorkspace` and resolves what differs per host: the `Xrm.WebApi` bridge (it
 * fails closed without one), and the Console session's auth / BFF URL / chat session. Everything else
 * comes from `useXrmReconciliationHostProps` (tested in `@spaarke/communication-components`).
 *
 * `@spaarke/communication-components` and `@spaarke/ui-components` are mocked at the module boundary: this test exercises the
 * widget's own wiring only, not the real reconciliation surface.
 */
import '@testing-library/jest-dom';
import * as React from 'react';
import { render, screen } from '@testing-library/react';

const workspaceProps = { marker: 'workspace-props' };
const chooserProps = { open: false };

const mockHostProps = jest.fn((_options: Record<string, unknown>) => ({ workspaceProps, chooserProps }));
const mockWorkspace = jest.fn((_props: Record<string, unknown>) =>
  React.createElement('div', { 'data-testid': 'mock-reconciliation-workspace' })
);

jest.mock('@spaarke/communication-components', () => ({
  __esModule: true,
  ReconciliationWorkspace: (props: Record<string, unknown>) => mockWorkspace(props),
  useXrmReconciliationHostProps: (options: Record<string, unknown>) => mockHostProps(options),
}));

let mockWebApi: unknown = {};
jest.mock('@spaarke/ui-components', () => ({
  __esModule: true,
  getXrm: () => (mockWebApi ? { WebApi: mockWebApi } : undefined),
  CreateRecordChooserModal: () => React.createElement('div', { 'data-testid': 'mock-chooser' }),
}));

const mockSetChatSessionId = jest.fn();
const mockFetch = jest.fn();
let mockChatSessionId: string | null = null;
jest.mock('../../../providers/useAiSession', () => ({
  __esModule: true,
  useAiSession: () => ({
    authenticatedFetch: mockFetch,
    bffBaseUrl: 'https://bff.example',
    chatSessionId: mockChatSessionId,
    setChatSessionId: mockSetChatSessionId,
  }),
}));

import { ReconciliationWorkspaceWidget } from '../ReconciliationWorkspaceWidget';

describe('ReconciliationWorkspaceWidget', () => {
  beforeEach(() => {
    mockWebApi = {};
    mockChatSessionId = null;
    mockHostProps.mockClear();
    mockWorkspace.mockClear();
    mockSetChatSessionId.mockClear();
  });

  it('mounts the shared workspace with the shared host props', () => {
    render(<ReconciliationWorkspaceWidget data={null} widgetType="communications-reconciliation" />);

    expect(screen.getByTestId('mock-reconciliation-workspace')).toBeInTheDocument();
    expect(mockWorkspace.mock.calls[0][0]).toMatchObject(workspaceProps);
  });

  it('gives the host hook the Console session wiring: auth fetch, BFF URL, the Xrm bridge and a chat-session accessor', () => {
    mockChatSessionId = 'held-session';
    render(<ReconciliationWorkspaceWidget data={null} widgetType="communications-reconciliation" />);

    const options = mockHostProps.mock.calls[0][0] as {
      authenticatedFetch: unknown;
      bffBaseUrl: unknown;
      webApi: unknown;
      chatSession: { get(): string | undefined; set(id: string): void };
    };
    expect(options.authenticatedFetch).toBe(mockFetch);
    expect(options.bffBaseUrl).toBe('https://bff.example');
    expect(options.webApi).toBe(mockWebApi);
    expect(options.chatSession.get()).toBe('held-session');
    options.chatSession.set('created-session');
    expect(mockSetChatSessionId).toHaveBeenCalledWith('created-session');
  });

  it('fails closed (renders nothing) without an Xrm.WebApi', () => {
    mockWebApi = undefined;
    const { container } = render(
      <ReconciliationWorkspaceWidget data={null} widgetType="communications-reconciliation" />
    );

    expect(container).toBeEmptyDOMElement();
    expect(mockWorkspace).not.toHaveBeenCalled();
  });
});
