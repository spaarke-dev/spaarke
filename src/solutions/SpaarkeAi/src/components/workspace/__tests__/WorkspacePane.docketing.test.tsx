/**
 * The Docketing button in the Workspace pane header, and the `rules-notice` handler behind its count
 * (spaarke-rules-engine-r1 task 609, issue #4477).
 */

import "@testing-library/jest-dom";
import * as React from "react";
import { act, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { FluentProvider, webLightTheme } from "@fluentui/react-components";
import { PaneEventBus, PaneEventBusProvider, announceNoticesArrived } from "@spaarke/ai-widgets";

let mockPending: () => Promise<unknown>;
let mockComposeLaunch: { composeMode: string } | null = null;
const mockFetch = jest.fn(async (url: string) => {
  if (url.includes("/api/notifications/pending")) return { ok: true, status: 200, json: mockPending };
  throw httpError(404);
});

jest.mock("@spaarke/ai-widgets", () => ({
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  ...(jest.requireActual("@spaarke/ai-widgets") as any),
  useAiSession: () => ({
    isAuthenticated: true,
    authenticatedFetch: mockFetch,
    bffBaseUrl: "https://test-bff.example.com",
    tenantId: "test-tenant",
    chatSessionId: "session-aaa",
    setChatSessionId: jest.fn(),
    entityContext: null,
    streaming: { onPaneEvent: null },
    streamingState: { isStreaming: false, tokenCount: 0 },
  }),
  resolveWorkspaceWidget: jest.fn(async (type: string) => () => <div data-testid={`widget-stub-${type}`} />),
}));
jest.mock("../../../hooks/useWorkspaceLayouts", () => ({
  useWorkspaceLayouts: () => ({
    layouts: [],
    activeLayout: null,
    isLoading: false,
    refetch: jest.fn(),
    setActiveLayoutById: jest.fn(),
  }),
}));
jest.mock("../../../services/pinnedWorkspaces", () => ({
  getPinnedWorkspaces: jest.fn(() => []),
  pinWorkspace: jest.fn(),
  unpinWorkspace: jest.fn(),
}));
jest.mock("@spaarke/compose-components/context/composeLaunchContext", () => ({
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  ...(jest.requireActual("@spaarke/compose-components/context/composeLaunchContext") as any),
  useComposeLaunch: () => mockComposeLaunch,
}));

import { WorkspacePane } from "../WorkspacePane";
import { getNotificationsClient, initNotificationsClient } from "../../../services/notificationsBootstrap";
import { httpError } from "../../../__tests__/helpers/httpError";

const rows = (count: number) => async () => ({
  items: Array.from({ length: count }, (_, at) => ({ outboxRowId: `n-${at}`, kind: "rules-notice", envelope: {} })),
});

beforeEach(() => {
  mockComposeLaunch = null;
  mockPending = rows(0);
  mockFetch.mockClear();
  Element.prototype.scrollIntoView ??= () => {};
  jest.spyOn(console, "warn").mockImplementation(() => {});
});
afterEach(() => jest.restoreAllMocks());

async function renderPane(): Promise<void> {
  render(
    <FluentProvider theme={webLightTheme}>
      <PaneEventBusProvider bus={new PaneEventBus()}>
        <WorkspacePane headerAccessory={<span data-testid="accessory" />} />
      </PaneEventBusProvider>
    </FluentProvider>,
  );
  await act(async () => {
    await new Promise(resolve => setTimeout(resolve, 0));
  });
}

describe("the Docketing button", () => {
  it("says how many notices wait and opens the Docketing tab, once", async () => {
    mockPending = rows(3);
    await renderPane();
    const button = await screen.findByRole("button", { name: "Docketing, 3 notices" });

    fireEvent.click(button);
    await screen.findByTestId("widget-stub-docketing");
    fireEvent.click(button);
    await act(async () => {});

    expect(screen.getAllByRole("tab", { name: /Docketing/ })).toHaveLength(1);
  });

  it("is there without a number when none wait", async () => {
    await renderPane();
    expect(screen.getByRole("button", { name: "Docketing" })).toHaveTextContent(/^Docketing$/);
  });

  it("takes its number away when the notices can no longer be read", async () => {
    mockPending = rows(3);
    await renderPane();
    await screen.findByRole("button", { name: "Docketing, 3 notices" });

    mockPending = async () => Promise.reject(new Error("no"));
    await act(async () => announceNoticesArrived());
    await waitFor(() => expect(screen.getByRole("button", { name: "Docketing" })).toHaveTextContent(/^Docketing$/), {
      timeout: 3000,
    });
  });

  it("is not in the header in Compose launch mode", async () => {
    mockComposeLaunch = { composeMode: "editor" };
    await renderPane();
    expect(screen.getByTestId("accessory")).toBeInTheDocument();
    expect(screen.queryByTestId("workspace-docketing-button")).not.toBeInTheDocument();
  });
});

it("counts again when a rules notice arrives", async () => {
  const handlers: Record<string, (event: unknown) => void> = {};
  jest.spyOn(getNotificationsClient(), "registerHandler").mockImplementation((kind, callback) => {
    handlers[kind as string] = callback as (event: unknown) => void;
    return () => {};
  });
  await initNotificationsClient();
  await renderPane();
  expect(screen.getByRole("button", { name: "Docketing" })).toBeInTheDocument();

  mockPending = rows(1);
  act(() => handlers["rules-notice"]({ outboxRowId: "n-0", kind: "rules-notice", source: "signalr" }));

  await waitFor(() => expect(screen.getByRole("button", { name: "Docketing, 1 notice" })).toBeInTheDocument(), {
    timeout: 3000,
  });
});
