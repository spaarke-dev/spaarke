/**
 * WorkspacePane — a chat without tabs says that no tab is open; the spinner shows only while something is still loading (#4956).
 */

import '@testing-library/jest-dom';
import * as React from 'react';
import { act, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

import { PaneEventBus, PaneEventBusProvider } from '@spaarke/ai-widgets';

let mockChatSessionId: string | null = 'session-empty';
let mockAreLayoutsLoading = false;
let mockAnalysisLaunch: object | null = null;

const TAB = { id: 'wstab-1-workspace', widgetType: 'workspace', widgetData: { layoutId: 'a' }, displayName: 'Alpha WS' };
/** Set by the test: lets the read of a session's tabs answer. */
let answer: Record<string, (tabs: object[]) => void> = {};

const mockFetch = jest.fn(async (url: string, init?: RequestInit): Promise<Response> => {
  const session = /\/sessions\/([^/]+)\/tabs/.exec(url)?.[1];
  if (!session) throw httpError(404);
  if ((init?.method ?? 'GET') !== 'GET') return { ok: true, status: 204, json: async () => ({}) } as Response;
  const tabs = await new Promise<object[]>(resolve => (answer[session] = resolve));
  return { ok: true, status: 200, json: async () => ({ tabs, activeTabId: null }) } as Response;
});

jest.mock('@spaarke/ai-widgets', () => ({
  ...jest.requireActual('@spaarke/ai-widgets'),
  useAiSession: () => ({
    isAuthenticated: true,
    authenticatedFetch: mockFetch,
    bffBaseUrl: 'https://test-bff.example.com',
    tenantId: 'test-tenant',
    chatSessionId: mockChatSessionId,
    setChatSessionId: jest.fn(),
    entityContext: null,
    streaming: { onPaneEvent: null },
    streamingState: { isStreaming: false, tokenCount: 0 },
  }),
  resolveWorkspaceWidget: jest.fn(async () => () => <div>widget</div>),
}));

jest.mock('../../shell/ThreePaneShell', () => ({
  useAnalysisLaunch: () => mockAnalysisLaunch,
  usePaneCollapseContext: () => null,
  useComposeLaunch: () => null,
}));

jest.mock('../../../hooks/useWorkspaceLayouts', () => ({
  useWorkspaceLayouts: () => ({ layouts: [], activeLayout: null, isLoading: mockAreLayoutsLoading, refetch: jest.fn() }),
}));

// Import AFTER mocks.
import { WorkspacePane } from '../WorkspacePane';
import { httpError } from '../../../__tests__/helpers/httpError';

const openPane = (): { rerender: () => void } => {
  const bus = new PaneEventBus();
  const build = (): React.JSX.Element => (
    <FluentProvider theme={webLightTheme}>
      <PaneEventBusProvider bus={bus}>
        <WorkspacePane />
      </PaneEventBusProvider>
    </FluentProvider>
  );
  const { rerender } = render(build());
  return { rerender: () => rerender(build()) };
};
const answerTabs = async (session: string, tabs: object[]): Promise<void> => {
  await waitFor(() => expect(answer[session]).toBeDefined());
  await act(async () => {
    answer[session](tabs);
    await new Promise(resolve => setTimeout(resolve, 50));
  });
};
const expectLoading = (): void => {
  expect(screen.getByRole('progressbar')).toBeInTheDocument();
  expect(screen.queryByText(/No tab is open/)).toBeNull();
};
const expectNoTabLine = (): void => {
  expect(screen.getByText('No tab is open. Open one from the Workspaces menu above.')).toBeInTheDocument();
  expect(screen.queryByRole('progressbar')).toBeNull();
};

beforeEach(() => {
  mockChatSessionId = 'session-empty';
  mockAreLayoutsLoading = false;
  mockAnalysisLaunch = null;
  answer = {};
  localStorage.clear();
  Element.prototype.scrollIntoView ??= function (): void {};
});

it('a chat without tabs shows the spinner until its tabs are read, then the line', async () => {
  openPane();
  expectLoading();
  await answerTabs('session-empty', []);
  expectNoTabLine();
});

it('the spinner stays while the workspaces of the person are loading', async () => {
  mockAreLayoutsLoading = true;
  const { rerender } = openPane();
  await answerTabs('session-empty', []);
  expectLoading();
  mockAreLayoutsLoading = false;
  rerender();
  expectNoTabLine();
});

it('after a switch from a chat with tabs the spinner shows until the tabs of the new chat are read', async () => {
  mockChatSessionId = 'session-tabs';
  const { rerender } = openPane();
  await answerTabs('session-tabs', [TAB]);
  expect(screen.getByRole('tab', { name: /alpha ws/i })).toBeInTheDocument();
  mockChatSessionId = 'session-empty';
  rerender();
  expect(screen.queryByRole('tab')).toBeNull();
  expectLoading();
  await answerTabs('session-empty', []);
  expectNoTabLine();
});

it('without a chat the line shows', async () => {
  mockChatSessionId = null;
  openPane();
  await waitFor(expectNoTabLine);
});

it('a page opened for an analysis keeps the spinner until its own tab is there', async () => {
  mockAnalysisLaunch = { mode: 'existing', analysisId: 'analysis-1' };
  openPane();
  await act(async () => void (await new Promise(resolve => setTimeout(resolve, 100))));
  expectLoading();
});
