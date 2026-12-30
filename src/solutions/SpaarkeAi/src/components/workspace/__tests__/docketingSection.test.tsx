/**
 * The Docketing workspace in the Console (spaarke-rules-engine-r1 task 609): the standard workspace row names a section of the
 * registry, that section shows the person's notices, and a `rules-notice` push makes it read them again.
 */

import "@testing-library/jest-dom";
import * as fs from "fs";
import * as path from "path";
import * as React from "react";
import { act, render, screen } from "@testing-library/react";
import { FluentProvider, webLightTheme } from "@fluentui/react-components";
import { SECTION_METADATA_CATALOG, type SectionFactoryContext } from "@spaarke/ui-components";
import { AiSessionContext } from "@spaarke/ai-widgets/providers/AiSessionProvider";
import { getSectionById } from "../../../../../LegalWorkspace/src/sectionRegistry";
import { getNotificationsClient, initNotificationsClient } from "../../../services/notificationsBootstrap";

const { layouts } = JSON.parse(
  fs.readFileSync(path.resolve(__dirname, "../../../../../../../scripts/system-layouts.json"), "utf8"),
) as { layouts: { name: string; sectionId: string; isDefault: boolean }[] };
const rows = layouts.filter(layout => layout.name === "Docketing");
const docketingRegistration = getSectionById(rows[0].sectionId)!;

afterEach(() => jest.restoreAllMocks());

const pending = (count: number) => ({
  items: Array.from({ length: count }, (_, at) => ({
    outboxRowId: `n-${at}`,
    kind: "rules-notice",
    envelope: { data: { noticeKind: "reminder" } },
  })),
});

it("is offered as a standard workspace: one layout row, its section and the layout wizard agree", () => {

  expect(rows).toHaveLength(1);
  expect(rows[0]).toMatchObject({ name: docketingRegistration.label, isDefault: false });

  const { id, label, description, category, icon, defaultHeight } = docketingRegistration;
  expect(SECTION_METADATA_CATALOG.find(entry => entry.id === id)).toMatchObject({
    label,
    description,
    category,
    icon,
    defaultHeight,
  });
});

it("shows the notices, and reads them again when a rules notice arrives", async () => {
  const handlers: Record<string, (event: unknown) => void> = {};
  jest.spyOn(getNotificationsClient(), "registerHandler").mockImplementation((kind, callback) => {
    handlers[kind as string] = callback as (event: unknown) => void;
    return () => {};
  });
  await initNotificationsClient(Promise.resolve());

  let waiting = 0;
  const session = {
    isAuthenticated: true,
    authenticatedFetch: jest.fn(async () => ({ ok: true, status: 200, json: async () => pending(waiting) })),
    bffBaseUrl: "https://test-bff.example.com",
  } as unknown as React.ContextType<typeof AiSessionContext>;
  const section = docketingRegistration.factory({} as SectionFactoryContext);
  if (section.type !== "content") throw new Error("the docketing section must be a content section");
  render(
    <FluentProvider theme={webLightTheme}>
      <AiSessionContext.Provider value={session}>{section.renderContent()}</AiSessionContext.Provider>
    </FluentProvider>,
  );
  expect(await screen.findByText("You have no notices.")).toBeInTheDocument();

  waiting = 1;
  act(() => handlers["rules-notice"]({ outboxRowId: "n-0", kind: "rules-notice", source: "signalr" }));

  expect(await screen.findByRole("tab", { name: /^Notices.*1 notice$/ }, { timeout: 3000 })).toBeInTheDocument();
});
