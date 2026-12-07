/**
 * LegalWorkspace's activity-feed `AISummaryDialog` — behaviour pin (#3122).
 *
 * LegalWorkspace has no Jest setup of its own; its source is bundled into this solution (the Console), so
 * its components are tested from here (same route as `workspaceGrid.launchSites.test.tsx`).
 *
 * The dialog composes the shared AI-summary frame from `@spaarke/ui-components`. This pins what the user
 * sees and does in the feed dialog — text, buttons and their order, and the loading / error / empty /
 * result states — so a change to the shared frame that alters this dialog fails here. The frame's own
 * contract is tested next to it in `@spaarke/ui-components`.
 */

import "@testing-library/jest-dom";
import * as React from "react";
import { act, fireEvent, render, screen, within } from "@testing-library/react";
import { FluentProvider, webLightTheme } from "@fluentui/react-components";
import {
  AISummaryDialog,
  type IAISummaryDialogProps,
  type IAISummaryResult,
} from "../../../../../LegalWorkspace/src/components/ActivityFeed/AISummaryDialog";

const RESULT: IAISummaryResult = {
  summary: "The vendor invoice is 30 days overdue.",
  confidence: 0.9,
  isMockData: false,
  suggestedActions: [
    { label: "Reply to vendor", type: "reply", iconKey: "ArrowReplyRegular" },
    { label: "Create a task", type: "create-task", iconKey: "TaskListSquareRegular" },
  ],
};

const MOCK_NOTICE = "Preview data — connect to BFF for live AI analysis";

function renderDialog(overrides: Partial<IAISummaryDialogProps> = {}) {
  const props: IAISummaryDialogProps = {
    isOpen: true,
    eventId: "evt-1",
    eventType: "invoice",
    eventTitle: "Invoice 1042 overdue",
    result: RESULT,
    isLoading: false,
    error: null,
    onClose: jest.fn(),
    onRetry: jest.fn(),
    onAddToTodo: jest.fn(),
    ...overrides,
  };
  render(
    <FluentProvider theme={webLightTheme}>
      <AISummaryDialog {...props} />
    </FluentProvider>
  );
  return props;
}

const dialog = () => screen.getByRole("dialog");

describe("AISummaryDialog (activity feed)", () => {
  it("renders nothing while closed", () => {
    renderDialog({ isOpen: false });
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  it("shows the title, the event-type label and the event title", () => {
    renderDialog();
    expect(dialog()).toHaveTextContent("AI Summary");
    expect(within(dialog()).getByLabelText("Event type: Invoice")).toHaveTextContent("Invoice");
    expect(within(dialog()).getByTitle("Invoice 1042 overdue")).toHaveTextContent("Invoice 1042 overdue");
  });

  it("falls back to a generic event-type label and omits an empty event title", () => {
    renderDialog({ eventType: undefined, eventTitle: "" });
    expect(within(dialog()).getByLabelText("Event type: Event")).toBeTruthy();
    expect(dialog().querySelector("[title]")).toBeNull();
  });

  it("orders the buttons: header dismiss, then the suggested actions, then Add to To Do", () => {
    renderDialog();
    const buttons = within(dialog()).getAllByRole("button");
    expect(buttons[0]).toHaveAttribute("aria-label", "Close AI Summary dialog");
    expect(buttons.slice(1, 3).map(b => b.textContent)).toEqual(["Reply to vendor", "Create a task"]);
    expect(buttons[buttons.length - 1]).toHaveTextContent("Add to To Do");
    expect(buttons[buttons.length - 1]).toHaveAttribute("aria-label", "Add this event to your To Do list");
  });

  it("shows the analysis, the confidence pill and the suggested actions", () => {
    renderDialog();
    const text = dialog().textContent ?? "";
    expect(text).toContain("Analysis");
    expect(text).toContain(RESULT.summary);
    expect(within(dialog()).getByLabelText("AI confidence: 90%")).toHaveTextContent("90% confidence");
    expect(text.indexOf("Analysis")).toBeLessThan(text.indexOf("Suggested actions"));
    expect(text).not.toContain(MOCK_NOTICE);
  });

  it("shows the preview notice only for mock data", () => {
    renderDialog({ result: { ...RESULT, isMockData: true } });
    expect(dialog()).toHaveTextContent(MOCK_NOTICE);
  });

  it("hides the suggested-actions section when the result has none", () => {
    renderDialog({ result: { ...RESULT, suggestedActions: [] } });
    expect(dialog()).not.toHaveTextContent("Suggested actions");
  });

  it("clicking a suggested action leaves the dialog open", () => {
    const props = renderDialog();
    jest.spyOn(console, "info").mockImplementation(() => undefined);
    fireEvent.click(within(dialog()).getByText("Reply to vendor"));
    expect(props.onClose).not.toHaveBeenCalled();
    expect(props.onAddToTodo).not.toHaveBeenCalled();
  });

  it("shows only the busy indicator while loading, and disables Add to To Do", () => {
    renderDialog({ isLoading: true, error: "ignored" });
    expect(dialog()).toHaveTextContent("Analyzing…");
    expect(dialog().querySelector('[aria-busy="true"]')).not.toBeNull();
    expect(dialog()).not.toHaveTextContent("Analysis");
    expect(dialog()).not.toHaveTextContent("ignored");
    expect(within(dialog()).getByText("Add to To Do").closest("button")).toBeDisabled();
  });

  it("shows the error with a working Retry and no result", () => {
    const props = renderDialog({ error: "The AI service is unavailable." });
    expect(dialog()).toHaveTextContent("The AI service is unavailable.");
    expect(dialog()).not.toHaveTextContent("Analysis");
    fireEvent.click(within(dialog()).getByText("Retry"));
    expect(props.onRetry).toHaveBeenCalledTimes(1);
  });

  it("shows no body when there is no result, no error and no load in flight", () => {
    renderDialog({ result: null });
    expect(dialog()).toHaveTextContent("AI Summary");
    expect(dialog()).not.toHaveTextContent("Analysis");
    expect(dialog()).not.toHaveTextContent("Analyzing");
    expect(within(dialog()).getAllByRole("button").map(b => b.getAttribute("aria-label"))).toEqual([
      "Close AI Summary dialog",
      "Add this event to your To Do list",
    ]);
  });

  it("closes from the header dismiss button", () => {
    const props = renderDialog();
    fireEvent.click(within(dialog()).getByLabelText("Close AI Summary dialog"));
    expect(props.onClose).toHaveBeenCalledTimes(1);
  });

  it("Add to To Do flags the event, then closes", () => {
    const props = renderDialog();
    act(() => {
      fireEvent.click(within(dialog()).getByText("Add to To Do"));
    });
    expect(props.onAddToTodo).toHaveBeenCalledWith("evt-1");
    expect(props.onClose).toHaveBeenCalledTimes(1);
  });
});
