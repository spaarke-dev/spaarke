/**
 * LegalWorkspace's activity-feed `AISummaryDialog` — behaviour pin (#3122, #3835).
 *
 * LegalWorkspace has no Jest setup of its own; its source is bundled into this solution (the Console), so
 * its components are tested from here (same route as `workspaceGrid.launchSites.test.tsx`).
 *
 * The dialog composes the shared AI-summary frame from `@spaarke/ui-components`. This pins what the user
 * sees and does in the feed dialog — text, buttons and their order, and the loading / error / empty /
 * result states — so a change to the shared frame that alters this dialog fails here. The frame's own
 * contract is tested next to it in `@spaarke/ui-components`.
 *
 * #3835: no control in the dialog may do nothing. Suggested actions arrive from the BFF as plain strings
 * and render as a plain list; there is no "Add to To Do" button (the feed has no flag-as-to-do path).
 */

import "@testing-library/jest-dom";
import * as React from "react";
import { fireEvent, render, screen, within } from "@testing-library/react";
import { FluentProvider, webLightTheme } from "@fluentui/react-components";
import {
  AISummaryDialog,
  type IAISummaryDialogProps,
  type IAISummaryResult,
} from "../../../../../LegalWorkspace/src/components/ActivityFeed/AISummaryDialog";

const RESULT: IAISummaryResult = {
  summary: "The vendor invoice is 30 days overdue.",
  confidence: 0.9,
  suggestedActions: ["Reply to vendor", "Create a task"],
};

function renderDialog(overrides: Partial<IAISummaryDialogProps> = {}) {
  const props: IAISummaryDialogProps = {
    isOpen: true,
    eventType: "invoice",
    eventTitle: "Invoice 1042 overdue",
    result: RESULT,
    isLoading: false,
    error: null,
    onClose: jest.fn(),
    onRetry: jest.fn(),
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

  it("has one button, the header dismiss: suggested actions are not controls and there is no Add to To Do", () => {
    renderDialog();
    const buttons = within(dialog()).getAllByRole("button");
    expect(buttons.map(b => b.getAttribute("aria-label"))).toEqual(["Close AI Summary dialog"]);
    expect(dialog()).not.toHaveTextContent("Add to To Do");
  });

  it("shows the analysis, the confidence pill and the suggested actions as a plain list", () => {
    renderDialog();
    const text = dialog().textContent ?? "";
    expect(text).toContain("Analysis");
    expect(text).toContain(RESULT.summary);
    expect(within(dialog()).getByLabelText("AI confidence: 90%")).toHaveTextContent("90% confidence");
    expect(text.indexOf("Analysis")).toBeLessThan(text.indexOf("Suggested actions"));
    const items = within(within(dialog()).getByLabelText("Suggested actions")).getAllByRole("listitem");
    expect(items.map(li => li.textContent)).toEqual(["Reply to vendor", "Create a task"]);
    expect(within(dialog()).queryByRole("button", { name: /reply to vendor|create a task/i })).toBeNull();
  });

  it("omits the confidence pill when there is no confidence to show", () => {
    renderDialog({ result: { ...RESULT, confidence: null } });
    expect(dialog()).toHaveTextContent(RESULT.summary);
    expect(dialog()).not.toHaveTextContent("confidence");
  });

  it("never shows the preview-data notice (the result always comes from the live BFF)", () => {
    renderDialog();
    expect(dialog()).not.toHaveTextContent("Preview data");
  });

  it("hides the suggested-actions section when the result has none", () => {
    renderDialog({ result: { ...RESULT, suggestedActions: [] } });
    expect(dialog()).not.toHaveTextContent("Suggested actions");
  });

  it("shows only the busy indicator while loading", () => {
    renderDialog({ isLoading: true, error: "ignored" });
    expect(dialog()).toHaveTextContent("Analyzing…");
    expect(dialog().querySelector('[aria-busy="true"]')).not.toBeNull();
    expect(dialog()).not.toHaveTextContent("Analysis");
    expect(dialog()).not.toHaveTextContent("ignored");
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
    ]);
  });

  it("closes from the header dismiss button", () => {
    const props = renderDialog();
    fireEvent.click(within(dialog()).getByLabelText("Close AI Summary dialog"));
    expect(props.onClose).toHaveBeenCalledTimes(1);
  });
});
