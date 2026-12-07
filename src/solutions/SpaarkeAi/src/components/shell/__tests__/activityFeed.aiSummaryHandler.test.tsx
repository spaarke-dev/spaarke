/**
 * ActivityFeed — the "AI Summary" handler keeps one identity across refetches (#3835).
 *
 * `FeedItemCard` is memoised; a handler that changed identity on every refetch (because it closed over the
 * event list) would re-render every card each time the feed refreshed. The feed reads the events through a
 * ref instead. The list is stubbed here to capture the `onAISummary` prop it is handed.
 *
 * Classification (ADR-038 §7): MAINTAIN — protects the card memo from a regression that is invisible to users
 * until the feed is large.
 */

import * as React from "react";
import { act, render } from "@testing-library/react";
import { FluentProvider, webLightTheme } from "@fluentui/react-components";

const captured: { onAISummary?: (id: string) => void }[] = [];
jest.mock("../../../../../LegalWorkspace/src/components/ActivityFeed/ActivityFeedList", () => ({
  ActivityFeedList: (props: { onAISummary?: (id: string) => void }) => {
    captured.push({ onAISummary: props.onAISummary });
    return null;
  },
}));
jest.mock("../../../../../LegalWorkspace/src/services/authInit", () => ({ authenticatedFetch: jest.fn() }));
jest.mock("../../../../../LegalWorkspace/src/config/runtimeConfig", () => ({ getBffBaseUrl: () => "https://bff.example" }));

import { ActivityFeed } from "../../../../../LegalWorkspace/src/components/ActivityFeed/ActivityFeed";
import type { IEvent } from "../../../../../LegalWorkspace/src/types/entities";

const event = (id: string): IEvent => ({
  sprk_eventid: id,
  sprk_eventname: `Event ${id}`,
  createdon: "2026-12-01T10:00:00Z",
  modifiedon: "2026-12-01T10:00:00Z",
});

describe("ActivityFeed onAISummary identity", () => {
  it("is the same function after the events change (a refetch)", () => {
    const wrap = (events: IEvent[]) => (
      <FluentProvider theme={webLightTheme}>
        <ActivityFeed webApi={{} as never} userId="user-1" mockEvents={events} />
      </FluentProvider>
    );
    const { rerender } = render(wrap([event("a"), event("b")]));
    const first = captured[captured.length - 1].onAISummary;
    expect(first).toBeDefined();

    act(() => {
      rerender(wrap([event("a"), event("b"), event("c")]));
    });

    expect(captured[captured.length - 1].onAISummary).toBe(first);
  });
});
