/** jsdom has no BroadcastChannel. This one delivers at once to every other open channel of the same name, in this window. */
export function installBroadcastChannel(): () => void {
  const open = new Set<FakeChannel>();
  class FakeChannel {
    onmessage: ((event: { data: unknown }) => void) | null = null;
    constructor(readonly name: string) {
      open.add(this);
    }
    postMessage(data: unknown): void {
      for (const other of [...open]) if (other !== this && other.name === this.name) other.onmessage?.({ data });
    }
    close(): void {
      open.delete(this);
    }
  }
  const global = globalThis as { BroadcastChannel?: unknown };
  const original = global.BroadcastChannel;
  global.BroadcastChannel = FakeChannel;
  return () => {
    global.BroadcastChannel = original;
  };
}
