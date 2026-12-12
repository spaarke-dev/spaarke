/**
 * ActivityFeed "AI Summary" wiring (#3835).
 *
 * The per-item "AI Summary" overflow-menu item used to do nothing: the dialog was never mounted and no code
 * called the summary endpoint. This mounts the real `ActivityFeed` (events supplied through `mockEvents`, the
 * way the feed supports in tests) and drives the menu: choosing "AI Summary" on an item opens the dialog and
 * POSTs that item's id to `/api/workspace/ai/summary`; the answer renders; the suggested actions are text,
 * not buttons; closing the dialog aborts the request.
 *
 * LegalWorkspace has no Jest setup of its own; it is bundled into this solution (the Console), so it is
 * tested from here (same route as `workspaceGrid.launchSites.test.tsx`).
 *
 * Classification (ADR-038 §7): MAINTAIN — the user-visible path from the feed menu to the BFF summary call.
 */

import "@testing-library/jest-dom";
import * as React from "react";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { FluentProvider, webLightTheme } from "@fluentui/react-components";

const mockAuthenticatedFetch = jest.fn();
jest.mock("../../../../../LegalWorkspace/src/services/authInit", () => ({
  authenticatedFetch: (...args: unknown[]) => mockAuthenticatedFetch(...args),
}));
jest.mock("../../../../../LegalWorkspace/src/config/runtimeConfig", () => ({
  getBffBaseUrl: () => "https://bff.example",
}));

import { ActivityFeed } from "../../../../../LegalWorkspace/src/components/ActivityFeed/ActivityFeed";
import type { IEvent } from "../../../../../LegalWorkspace/src/types/entities";
import { installLayout, uninstallLayout } from "../../../__tests__/helpers/jsdomLayout";

const EVENTS: IEvent[] = [
  {
    sprk_eventid: "evt-1",
    sprk_eventname: "Invoice 1042 overdue",
    eventTypeName: "Task",
    createdon: "2026-12-01T10:00:00Z",
    modifiedon: "2026-12-02T10:00:00Z",
  },
  {
    sprk_eventid: "evt-2",
    sprk_eventname: "Filing deadline Friday",
    eventTypeName: "Task",
    createdon: "2026-12-01T09:00:00Z",
    modifiedon: "2026-12-01T09:00:00Z",
  },
];

const BODY = {
  analysis: "The invoice is 30 days overdue.",
  suggestedActions: ["Reply to the vendor", "Escalate to finance"],
  confidence: 0.82,
  generatedAt: "2026-12-06T10:00:00Z",
};

function renderFeed() {
  return render(
    <FluentProvider theme={webLightTheme}>
      <ActivityFeed webApi={{} as never} userId="user-1" mockEvents={EVENTS} />
    </FluentProvider>
  );
}

/** Open the overflow menu of the card titled `title` and choose "AI Summary". */
async function chooseAISummary(title: string) {
  const card = (await screen.findByText(title)).closest("[class]")!.parentElement!;
  // The title's nearest ancestor holding a "More actions" button is that item's card.
  let scope: HTMLElement | null = card;
  while (scope && within(scope).queryAllByLabelText("More actions").length !== 1) scope = scope.parentElement;
  if (!scope) throw new Error(`no card found for ${title}`);
  fireEvent.click(within(scope).getByLabelText("More actions"));
  fireEvent.click(await screen.findByRole("menuitem", { name: "AI Summary" }));
}

beforeAll(() => {
  // jsdom has no IntersectionObserver; the feed list uses one to grow its window on scroll.
  (globalThis as { IntersectionObserver?: unknown }).IntersectionObserver = class {
    observe() {}
    unobserve() {}
    disconnect() {}
  };
});

beforeEach(() => {
  mockAuthenticatedFetch.mockReset();
  // Without browser geometry the Dialog's modalizer never activates and tabster hides the surface (aria-hidden) 250 ms after
  // it opens, so role queries inside it pass only on a fast machine (see jsdomLayout.ts).
  installLayout();
});

afterEach(() => {
  uninstallLayout();
});

describe("ActivityFeed AI Summary", () => {
  it("opens the dialog and POSTs that item's id to the summary endpoint", async () => {
    mockAuthenticatedFetch.mockResolvedValue({ ok: true, status: 200, json: async () => BODY });
    renderFeed();

    await chooseAISummary("Filing deadline Friday");

    const dialog = await screen.findByRole("dialog");
    expect(dialog).toHaveTextContent("AI Summary");
    expect(within(dialog).getByTitle("Filing deadline Friday")).toBeInTheDocument();

    await waitFor(() => expect(mockAuthenticatedFetch).toHaveBeenCalledTimes(1));
    const [url, init] = mockAuthenticatedFetch.mock.calls[0];
    expect(url).toBe("https://bff.example/api/workspace/ai/summary");
    expect(init.method).toBe("POST");
    expect(JSON.parse(init.body)).toEqual({ entityType: "sprk_event", entityId: "evt-2" });

    await waitFor(() => expect(dialog).toHaveTextContent(BODY.analysis));
    expect(dialog).toHaveTextContent("82% confidence");
  });

  it("renders no suggested-action button: the actions are plain text", async () => {
    mockAuthenticatedFetch.mockResolvedValue({ ok: true, status: 200, json: async () => BODY });
    renderFeed();

    await chooseAISummary("Invoice 1042 overdue");
    const dialog = await screen.findByRole("dialog");
    await waitFor(() => expect(dialog).toHaveTextContent("Reply to the vendor"));

    expect(within(dialog).queryByRole("button", { name: /reply to the vendor|escalate to finance/i })).toBeNull();
    // The only control left is the header dismiss: nothing in the dialog is a button that does nothing.
    expect(within(dialog).getAllByRole("button").map(b => b.getAttribute("aria-label"))).toEqual([
      "Close AI Summary dialog",
    ]);
    expect(within(dialog).getAllByRole("listitem").map(li => li.textContent)).toEqual([
      "Reply to the vendor",
      "Escalate to finance",
    ]);
  });

  it("shows the friendly message with a working Retry when the item is not found", async () => {
    mockAuthenticatedFetch.mockRejectedValueOnce(Object.assign(new Error("RAW"), { status: 404 }));
    mockAuthenticatedFetch.mockResolvedValueOnce({ ok: true, status: 200, json: async () => BODY });
    renderFeed();

    await chooseAISummary("Invoice 1042 overdue");
    const dialog = await screen.findByRole("dialog");
    await waitFor(() =>
      expect(dialog).toHaveTextContent("This item could not be found or you don't have access to it.")
    );
    expect(dialog).not.toHaveTextContent("RAW");

    fireEvent.click(within(dialog).getByText("Retry"));
    await waitFor(() => expect(dialog).toHaveTextContent(BODY.analysis));
    expect(mockAuthenticatedFetch).toHaveBeenCalledTimes(2);
  });

  it("shows the error state with Retry, not the canned text, when the BFF answers 200 with isFallback", async () => {
    mockAuthenticatedFetch.mockResolvedValueOnce({
      ok: true,
      status: 200,
      json: async () => ({
        analysis: "CANNED TEMPLATE TEXT about a high-priority deadline",
        suggestedActions: ["Canned action"],
        confidence: 0.5,
        generatedAt: "2026-12-06T10:00:00Z",
        isFallback: true,
      }),
    });
    mockAuthenticatedFetch.mockResolvedValueOnce({ ok: true, status: 200, json: async () => BODY });
    renderFeed();

    await chooseAISummary("Invoice 1042 overdue");
    const dialog = await screen.findByRole("dialog");
    await waitFor(() => expect(dialog).toHaveTextContent("The AI summary could not be generated. Please try again."));
    expect(dialog).not.toHaveTextContent("CANNED");
    expect(dialog).not.toHaveTextContent("50% confidence");
    expect(dialog).not.toHaveTextContent("Analysis");

    fireEvent.click(within(dialog).getByText("Retry"));
    await waitFor(() => expect(dialog).toHaveTextContent(BODY.analysis));
  });

  it("shows no confidence pill when the response carries no usable confidence", async () => {
    mockAuthenticatedFetch.mockResolvedValue({
      ok: true,
      status: 200,
      json: async () => ({ ...BODY, confidence: undefined }),
    });
    renderFeed();

    await chooseAISummary("Invoice 1042 overdue");
    const dialog = await screen.findByRole("dialog");
    await waitFor(() => expect(dialog).toHaveTextContent(BODY.analysis));
    expect(dialog).not.toHaveTextContent("% confidence");
  });

  it("shows no full-screen loading overlay while the dialog chunk loads or the request runs", async () => {
    mockAuthenticatedFetch.mockImplementation(() => new Promise(() => undefined));
    renderFeed();

    await chooseAISummary("Invoice 1042 overdue");
    await screen.findByRole("dialog");
    expect(screen.queryByLabelText("Loading AI summary")).toBeNull();
  });

  it("closing the dialog removes it and aborts the request", async () => {
    mockAuthenticatedFetch.mockImplementation(() => new Promise(() => undefined));
    renderFeed();

    await chooseAISummary("Invoice 1042 overdue");
    const dialog = await screen.findByRole("dialog");
    await waitFor(() => expect(mockAuthenticatedFetch).toHaveBeenCalledTimes(1));
    const signal: AbortSignal = mockAuthenticatedFetch.mock.calls[0][1].signal;
    expect(dialog).toHaveTextContent("Analyzing…");

    fireEvent.click(within(dialog).getByLabelText("Close AI Summary dialog"));

    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(signal.aborted).toBe(true);
  });
});
