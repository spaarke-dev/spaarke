import { settleWithin } from "../settleWithin";

describe("settleWithin", () => {
  beforeEach(() => jest.useFakeTimers());
  afterEach(() => jest.useRealTimers());

  it("resolves as soon as the work settles, resolved or rejected, and leaves no timer", async () => {
    await settleWithin(Promise.resolve("x"), 4000);
    await settleWithin(Promise.reject(new Error("no")), 4000);
    expect(jest.getTimerCount()).toBe(0);
  });

  it("resolves at the limit when the work is still running", async () => {
    let settled = false;
    void settleWithin(new Promise(() => undefined), 4000).then(() => (settled = true));

    await jest.advanceTimersByTimeAsync(3999);
    expect(settled).toBe(false);
    await jest.advanceTimersByTimeAsync(1);
    expect(settled).toBe(true);
  });
});
