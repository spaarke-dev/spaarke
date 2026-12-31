/**
 * MemoryDialog: "Forget everything" also deletes the person's pinned notes, so the page says so and offers it for pins alone.
 */
import * as React from "react";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { FluentProvider, webLightTheme } from "@fluentui/react-components";
import { FORGET_EVERYTHING_QUESTION, MemoryDialog } from "../MemoryDialog";

const FACT = { id: "f1", factType: "KeyFact", key: "Citation style", value: "Bluebook", source: "user", confidence: 1, createdAt: "" };
const NOTHING = "The Assistant hasn't remembered anything about you yet.";

function show(facts: unknown[] | Error, pins: unknown[] | Error) {
  const fetchMock = jest.fn(async (url: string, init?: RequestInit) => {
    if (init?.method === "DELETE") return { ok: true, status: 204 } as Response;
    const items = url.endsWith("/api/memory/pins") ? pins : facts;
    if (items instanceof Error) throw items;
    return { ok: true, status: 200, json: async () => ({ items, count: items.length }) } as Response;
  });
  render(
    <FluentProvider theme={webLightTheme}>
      <MemoryDialog open onClose={jest.fn()} authenticatedFetch={fetchMock} bffBaseUrl="https://bff.test" />
    </FluentProvider>
  );
  return fetchMock;
}

const forgetEverything = () => screen.getByRole("button", { name: "Forget everything" }) as HTMLButtonElement;
const erased = (fetchMock: jest.Mock) => fetchMock.mock.calls.filter(([, init]) => init?.method === "DELETE").map(([url]) => url);

describe("MemoryDialog", () => {
  let confirmSpy: jest.SpyInstance;
  beforeEach(() => {
    confirmSpy = jest.spyOn(window, "confirm").mockReturnValue(true);
  });
  afterEach(() => confirmSpy.mockRestore());

  it("names the pinned notes, also on records, and that it cannot be undone, before it forgets everything", async () => {
    confirmSpy.mockReturnValue(false);
    const fetchMock = show([FACT], []);
    await screen.findByText("Citation style");

    fireEvent.click(forgetEverything());

    const asked = confirmSpy.mock.calls[0][0] as string;
    expect(asked).toBe(FORGET_EVERYTHING_QUESTION);
    expect(asked).toMatch(/all your own pinned notes, including the ones on records/);
    expect(asked).toMatch(/can't be undone/);
    expect(erased(fetchMock)).toEqual([]);
  });

  it("offers it to a person who has only pinned notes, and does not say there is nothing", async () => {
    const fetchMock = show([], [{}, {}]);
    await screen.findByText(/You have 2 pinned notes\./);
    expect(screen.queryByText(NOTHING)).toBeNull();
    expect(forgetEverything().disabled).toBe(false);

    fireEvent.click(forgetEverything());

    await screen.findByText(NOTHING);
    expect(erased(fetchMock)).toEqual(["https://bff.test/api/memory/user"]);
    expect(forgetEverything().disabled).toBe(true);
  });

  it("does not say there is nothing when the pinned notes could not be read", async () => {
    show([], new Error("no answer"));
    await screen.findByText(/pinned notes couldn't be checked/);
    expect(forgetEverything().disabled).toBe(false);
  });

  it("offers nothing when there is nothing", async () => {
    show([], []);
    await screen.findByText(NOTHING);
    expect(forgetEverything().disabled).toBe(true);
  });

  it("shows what is left after a failed attempt, and lets the person try again", async () => {
    const fetchMock = show([FACT], []);
    await screen.findByText("Citation style");
    fetchMock.mockImplementationOnce(async () => {
      throw new Error("no answer");
    });

    fireEvent.click(forgetEverything());

    await screen.findByText(/Couldn't clear all of your memory/);
    await screen.findByText("Citation style");
    expect(fetchMock.mock.calls.filter(([url, init]) => init?.method === "GET" && url.endsWith("/api/memory/user"))).toHaveLength(2);
    await waitFor(() => expect(forgetEverything().disabled).toBe(false));

    fireEvent.click(forgetEverything());

    await screen.findByText(NOTHING);
    expect(screen.queryByText(/Couldn't clear/)).toBeNull();
  });

  it("keeps the list when one fact could not be forgotten", async () => {
    const fetchMock = show([FACT], []);
    await screen.findByText("Citation style");
    fetchMock.mockImplementationOnce(async () => {
      throw new Error("no answer");
    });

    fireEvent.click(screen.getByRole("button", { name: 'Forget "Citation style"' }));

    await screen.findByText(/Couldn't forget that item/);
    expect(screen.queryByText("Citation style")).not.toBeNull();
    await waitFor(() => expect(forgetEverything().disabled).toBe(false));
  });

  it("does not offer it when the facts could not be read", async () => {
    show(new Error("no answer"), [{}]);
    await screen.findByText(/Couldn't load your memory/);
    await waitFor(() => expect(forgetEverything().disabled).toBe(true));
  });
});
