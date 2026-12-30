/**
 * ReconciliationWorkspaceWidget — host wiring unit tests.
 *
 * The widget mounts the shared `ReconciliationWorkspace` and resolves what differs per host: the `Xrm.WebApi` bridge (it
 * fails closed without one), the Console session's auth / BFF URL / chat session, and the view switcher. Everything else
 * comes from `useXrmReconciliationHostProps` (tested in `@spaarke/communication-components`).
 *
 * `@spaarke/communication-components` and `@spaarke/ui-components` are mocked at the module boundary: this test exercises the
 * widget's own wiring only, not the real reconciliation surface.
 */
import '@testing-library/jest-dom';
import * as React from 'react';
import { act, render, screen } from '@testing-library/react';

const mockSharedViews = [
  { id: 'view-needs-review', name: 'Needs review', isDefault: true },
  { id: 'view-all', name: 'All' },
];
const workspaceProps = { marker: 'workspace-props' };
const chooserProps = { open: false };

const mockHostProps = jest.fn((_options: Record<string, unknown>) => ({ workspaceProps, chooserProps }));
const mockWorkspace = jest.fn((_props: Record<string, unknown>) =>
  React.createElement('div', { 'data-testid': 'mock-reconciliation-workspace' })
);

// Counts mounts and unmounts of the workspace, so a test can tell a re-render from a remount.
const mockLifecycle = { mounts: 0, unmounts: 0 };

jest.mock('@spaarke/communication-components', () => ({
  __esModule: true,
  RECONCILIATION_VIEWS: mockSharedViews,
  ReconciliationWorkspace: (props: Record<string, unknown>) => {
    React.useEffect(() => {
      mockLifecycle.mounts++;
      return () => {
        mockLifecycle.unmounts++;
      };
    }, []);
    return mockWorkspace(props);
  },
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
    mockLifecycle.mounts = 0;
    mockLifecycle.unmounts = 0;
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

  // Owner decision 2026-12-06: the Console widget offers the same views as the standalone page.
  it('passes the shared RECONCILIATION_VIEWS to the workspace, so the Console shows the view switcher', () => {
    render(<ReconciliationWorkspaceWidget data={null} widgetType="communications-reconciliation" />);

    expect(mockWorkspace.mock.calls[0][0].views).toBe(mockSharedViews);
  });

  // Review F1 (#3099): a remount resets the chosen view and closes the browse shell. The workspace refreshes the confirmed row
  // in place, so a confirm must not remount it (the code page behaves the same way).
  it('keeps the workspace mounted when an association is confirmed, so the chosen view survives', () => {
    render(<ReconciliationWorkspaceWidget data={null} widgetType="communications-reconciliation" />);
    const options = mockHostProps.mock.calls[0][0] as { onAssociationsChanged: () => void };

    act(() => options.onAssociationsChanged());

    expect(mockLifecycle.mounts).toBe(1);
    expect(mockLifecycle.unmounts).toBe(0);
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
