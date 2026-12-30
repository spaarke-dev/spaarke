/**
 * Sign-in popups against the REAL installed msal-browser (whichever major the matrix leg loads): a user who closes or
 * loses the popup can start another by clicking again (#3891, owner rule "no sign-in regression").
 *
 * msal-browser 3/4 poll the popup and report a closed one at once. msal-browser 5 waits for the redirect bridge page and
 * does not notice a closed popup until `popupBridgeTimeout` (5 minutes here), and meanwhile refuses another popup with
 * `interaction_in_progress`. So on 5 a click must REPLACE the waiting popup, and the replaced call's late outcome must
 * change nothing.
 *
 * Only the browser and the network are faked: `window.open`, `BroadcastChannel` (the bridge) and the token endpoint.
 */
import { SpaarkeAuthProvider } from '../src/SpaarkeAuthProvider';
import { BrowserMsalStrategy } from '../src/strategies/BrowserMsalStrategy';
import { POPUP_BRIDGE_TIMEOUT_MS, POPUP_CALLER_WAIT_MS } from '../src/msalCompat';
import type { IAuthConfig } from '../src/types';

jest.setTimeout(20_000);

const { version } = jest.requireActual<{ version: string }>('@azure/msal-browser');
const V5 = Number(version.split('.')[0]) >= 5;
const onV5 = V5 ? it : it.skip;
const onV3V4 = V5 ? it.skip : it;
/** 5.6.2 sends no `state` with a sign-out request and does not wait for its popup; later 5.x does. */
const V5_MIN = version === '5.6.2';
const onLatestV5 = V5 && !V5_MIN ? it : it.skip;

const TENANT = '11111111-1111-1111-1111-111111111111';
const CLIENT = '22222222-2222-2222-2222-222222222222';
const SCOPE = 'api://bff-app-id/user_impersonation';
const config: Required<IAuthConfig> = {
  clientId: CLIENT,
  authority: `https://login.microsoftonline.com/${TENANT}`,
  tenantId: TENANT,
  redirectUri: 'http://localhost/',
  bffApiScope: SCOPE,
  bffBaseUrl: 'http://localhost/api',
  proactiveRefresh: false,
  requireXrm: false,
  requireSilentOnly: false,
  requireTenantAuthority: true,
};

const b64url = (o: unknown): string => Buffer.from(JSON.stringify(o)).toString('base64url');

/** A popup window. `url` is the /authorize URL MSAL sent it to; it reads as cross-origin until `respond`. */
class FakePopup {
  closed = false;
  url = '';
  hash = '';
  opener: unknown = null;
  readonly document = { title: '' };
  readonly history = { replaceState: () => undefined };
  readonly location: { href: string; hash: string; search: string; assign: (u: string) => void };
  constructor() {
    const read = (): string => {
      if (this.url && !this.hash) throw new Error('cross-origin');
      return this.url ? `http://localhost/${this.hash}` : 'about:blank';
    };
    const popup = this;
    this.location = {
      get href() {
        return read();
      },
      get hash() {
        return popup.hash;
      },
      search: '',
      assign: (u: string) => {
        popup.url = u;
      },
    };
  }
  focus(): void {}
  close(): void {
    this.closed = true;
  }
}

/** The bridge: MSAL 5 listens on a channel named after the request's state id. */
class FakeChannel {
  static open: FakeChannel[] = [];
  onmessage: ((e: { data: unknown }) => void) | null = null;
  constructor(readonly name: string) {
    FakeChannel.open.push(this);
  }
  postMessage(): void {}
  addEventListener(): void {} // the library's own logout broadcast
  removeEventListener(): void {}
  close(): void {
    FakeChannel.open = FakeChannel.open.filter(c => c !== this);
  }
}

let popups: FakePopup[];
const codes = new Map<string, { user: string; nonce: string }>();

/** The channel on which MSAL 5 still listens for this popup's response; undefined once it has stopped. */
const bridgeOf = (popup: FakePopup | undefined): FakeChannel | undefined => {
  if (!popup?.url) return undefined;
  const state = new URL(popup.url).searchParams.get('state') ?? '';
  const { id } = JSON.parse(Buffer.from(state.split('|')[0], 'base64').toString());
  return FakeChannel.open.find(c => c.name === id);
};

/** The user completes sign-in in this popup as `user`: the redirect page reports the code back. */
function completeSignIn(popup: FakePopup, user: string): void {
  const query = new URL(popup.url).searchParams;
  const state = query.get('state') ?? '';
  const code = `code-${codes.size}`;
  codes.set(code, { user, nonce: query.get('nonce') ?? '' });
  const clientInfo = b64url({ uid: user, utid: TENANT });
  const hash = `#code=${code}&client_info=${clientInfo}&state=${encodeURIComponent(state)}`;
  if (!V5) {
    popup.hash = hash;
    return;
  }
  popup.closed = true; // the bridge page closes itself
  bridgeOf(popup)?.onmessage?.({ data: { v: 1, payload: hash } });
}

const EXP = Math.floor(Date.now() / 1000) + 3600; // fixed, so the same user's token compares equal a second later
const accessTokenFor = (user: string): string =>
  `${b64url({ alg: 'none' })}.${b64url({ oid: user, tid: TENANT, exp: EXP })}.sig`;

/** Entra: the token endpoint redeems a code; anything else (metadata lookups) is offline. */
const fakeFetch = jest.fn(async (url: string, init?: { body?: string }) => {
  const body = new URLSearchParams(init?.body ?? '');
  const grant = codes.get(body.get('code') ?? '');
  if (!String(url).includes('/oauth2/v2.0/token') || !grant) throw new TypeError('offline');
  const now = Math.floor(Date.now() / 1000);
  const id_token = `${b64url({ alg: 'none' })}.${b64url({
    aud: CLIENT,
    iss: `https://login.microsoftonline.com/${TENANT}/v2.0`,
    iat: now,
    nbf: now,
    exp: now + 3600,
    oid: grant.user,
    sub: grant.user,
    tid: TENANT,
    nonce: grant.nonce,
    preferred_username: `${grant.user}@spaarke.test`,
    ver: '2.0',
  })}.sig`;
  const payload = {
    token_type: 'Bearer',
    scope: SCOPE,
    expires_in: 3600,
    ext_expires_in: 3600,
    access_token: accessTokenFor(grant.user),
    refresh_token: `rt-${grant.user}`,
    id_token,
    client_info: b64url({ uid: grant.user, utid: TENANT }),
  };
  return {
    status: 200,
    ok: true,
    headers: new Map(),
    json: async () => payload,
    text: async () => JSON.stringify(payload),
  };
});

const USER = 'a0000000-0000-0000-0000-00000000000a';
const OTHER = 'b0000000-0000-0000-0000-00000000000b';

/** Real time passes (Web Crypto needs it) until `check` holds. */
async function until(check: () => boolean, what: string): Promise<void> {
  for (let i = 0; i < 400; i++) {
    if (check()) return;
    // eslint-disable-next-line no-await-in-loop
    await new Promise(resolve => setTimeout(resolve, 10));
  }
  throw new Error(`timed out waiting for: ${what}`);
}

async function signedOutProvider(): Promise<{ provider: SpaarkeAuthProvider; strategy: BrowserMsalStrategy }> {
  const strategy = new BrowserMsalStrategy(config);
  const provider = new SpaarkeAuthProvider(config, strategy);
  await (strategy as unknown as { _ensureInitialized(): Promise<unknown> })._ensureInitialized();
  // Silent sign-in has nothing to work with; everything popup-related stays real.
  jest.spyOn(strategy.getMsalInstance()!, 'ssoSilent').mockRejectedValue(new Error('login_required'));
  return { provider, strategy };
}

const settled = (p: Promise<unknown>): (() => boolean) => {
  let done = false;
  void p.then(
    () => (done = true),
    () => (done = true)
  );
  return () => done;
};

const tokenUser = async (provider: SpaarkeAuthProvider): Promise<string> =>
  JSON.parse(Buffer.from((await provider.getAccessToken()).split('.')[1], 'base64url').toString()).oid;

describe(`sign-in popups on the real msal-browser ${version}`, () => {
  const saved = { open: window.open, channel: globalThis.BroadcastChannel, fetch: globalThis.fetch };

  beforeEach(() => {
    popups = [];
    codes.clear();
    FakeChannel.open = [];
    Object.defineProperty(window, 'crypto', {
      value: (jest.requireActual('crypto') as typeof import('crypto')).webcrypto,
      configurable: true,
    });
    const { TextEncoder, TextDecoder } = jest.requireActual('util') as typeof import('util');
    Object.assign(globalThis, { TextEncoder, TextDecoder }); // jsdom has neither
    window.open = jest.fn(() => {
      const popup = new FakePopup();
      popups.push(popup);
      return popup;
    }) as unknown as typeof window.open;
    (globalThis as unknown as { BroadcastChannel: unknown }).BroadcastChannel = FakeChannel;
    (globalThis as unknown as { fetch: unknown }).fetch = fakeFetch;
    (['info', 'warn', 'error'] as const).forEach(m => jest.spyOn(console, m).mockImplementation(() => undefined));
  });

  afterEach(() => {
    window.open = saved.open;
    globalThis.BroadcastChannel = saved.channel;
    globalThis.fetch = saved.fetch;
    jest.restoreAllMocks();
    localStorage.clear();
    sessionStorage.clear();
  });

  it('a click signs the user in through the popup', async () => {
    const { provider } = await signedOutProvider();

    const click = provider.signInInteractive();
    await until(() => !!popups[0]?.url, 'the popup to reach the sign-in page');
    completeSignIn(popups[0], USER);

    expect(await click).toEqual({ ok: true });
    expect(await tokenUser(provider)).toBe(USER);
  });

  it('the user closes the popup and clicks again: a new popup opens and signs them in, without a reload', async () => {
    const { provider } = await signedOutProvider();
    const first = provider.signInInteractive();
    await until(() => !!popups[0]?.url, 'the first popup');

    popups[0].close();
    if (!V5) expect(await first).toEqual({ ok: false, failure: 'failed' }); // 3/4 notice at once
    const second = provider.signInInteractive();
    await until(() => !!popups[1]?.url, 'the second popup');
    completeSignIn(popups[1], USER);

    expect(await second).toEqual({ ok: true });
    expect(await tokenUser(provider)).toBe(USER);
    // The first click is answered with the outcome that counts, not left waiting for a timeout.
    if (V5) expect(await first).toEqual({ ok: true });
  });

  it('a click takes over from a page-load popup that nobody is using', async () => {
    const { provider } = await signedOutProvider();
    const pageLoad = provider.getAccessToken(); // silent fails, so MSAL opens its last-resort popup
    await until(() => !!popups[0]?.url, 'the page-load popup');

    if (!V5) {
      popups[0].close();
      expect(await pageLoad).toBe('');
    }
    const click = provider.signInInteractive();
    await until(() => !!popups[1]?.url, "the click's popup");
    completeSignIn(popups[1], USER);

    expect(await click).toEqual({ ok: true });
    if (V5) expect(await pageLoad).toBe(accessTokenFor(USER)); // the waiting request gets the token too
  });

  it('a click while silent sign-in is still running opens the popup after about a second; the silent run opens none (#4627)', async () => {
    const strategy = new BrowserMsalStrategy(config);
    const provider = new SpaarkeAuthProvider(config, strategy);
    // The silent iframe stays on the (cross-origin) sign-in page; jsdom would show it as an empty same-origin page.
    const crossOrigin = {
      get location() {
        throw new Error('cross-origin');
      },
    } as unknown as Window;
    jest.spyOn(HTMLIFrameElement.prototype, 'contentWindow', 'get').mockReturnValue(crossOrigin);
    jest.useFakeTimers({ advanceTimers: true });
    try {
      await (strategy as unknown as { _ensureInitialized(): Promise<unknown> })._ensureInitialized();
      const ssoSilent = jest.spyOn(strategy.getMsalInstance()!, 'ssoSilent');
      const background = provider.getAccessToken(); // the real ssoSilent: its hidden iframe never answers
      await until(() => document.querySelectorAll('iframe').length > 0, 'the silent iframe');

      const click = provider.signInInteractive();
      await until(() => !!popups[0]?.url, "the click's popup");
      // ssoSilent gives up after about 10 s; acquire()'s own popup must not open.
      const gaveUp = settled(ssoSilent.mock.results[0].value);
      for (let i = 0; i < 60 && !gaveUp(); i++) {
        jest.advanceTimersByTime(1000);
        // eslint-disable-next-line no-await-in-loop
        await jest.advanceTimersByTimeAsync(0);
      }
      expect(gaveUp()).toBe(true);
      await jest.advanceTimersByTimeAsync(1000);
      expect(popups).toHaveLength(1);
      expect(popups[0].closed).toBe(false);
      completeSignIn(popups[0], USER);

      expect(await click).toEqual({ ok: true });
      expect(await background).toBe(accessTokenFor(USER));
      expect(popups).toHaveLength(1);
    } finally {
      jest.useRealTimers();
    }
  });

  onV5(
    'three clicks: the abandoned second popup, which MSAL no longer cancels, signs nobody in when it ends late',
    async () => {
      const { provider, strategy } = await signedOutProvider();
      void provider.signInInteractive();
      await until(() => !!popups[0]?.url, 'popup 1');
      void provider.signInInteractive();
      await until(() => !!popups[1]?.url, 'popup 2');
      // The cancelled first call removed MSAL's lock on its way out, so MSAL sees nothing to cancel for click 3.
      const third = provider.signInInteractive();
      await until(() => !!popups[2]?.url, 'popup 3');
      completeSignIn(popups[2], USER);
      expect(await third).toEqual({ ok: true });

      const pageAccount = () => (strategy as unknown as { _pageAccount: { homeAccountId: string } })._pageAccount;
      expect(pageAccount().homeAccountId).toContain(USER);
      expect(bridgeOf(popups[1])).toBeDefined(); // MSAL still listens to the abandoned popup
      const redeemed = fakeFetch.mock.calls.length;
      completeSignIn(popups[1], OTHER);
      await until(() => fakeFetch.mock.calls.length > redeemed, 'MSAL to redeem the late code');
      await until(() => strategy.getMsalInstance()!.getAllAccounts().length === 2, 'MSAL to cache the late account');
      await new Promise(resolve => setTimeout(resolve, 50));

      expect(pageAccount().homeAccountId).toContain(USER);
      expect(await tokenUser(provider)).toBe(USER);
    }
  );

  onV5('a popup still open after 4 minutes of MFA completes', async () => {
    const { provider } = await signedOutProvider();
    jest.useFakeTimers({ advanceTimers: true });
    try {
      const click = provider.signInInteractive();
      const done = settled(click);
      await until(() => !!bridgeOf(popups[0]), 'MSAL to wait for the bridge');
      await jest.advanceTimersByTimeAsync(4 * 60 * 1000);
      expect(done()).toBe(false);
      completeSignIn(popups[0], USER);

      expect(await click).toEqual({ ok: true });
    } finally {
      jest.useRealTimers();
    }
  });

  it('silent sign-in fails while a click is waiting for it: the click opens the only popup and signs in', async () => {
    const { provider, strategy } = await signedOutProvider();
    let fail!: (e: Error) => void;
    const ssoSilent = jest
      .spyOn(strategy.getMsalInstance()!, 'ssoSilent')
      .mockReturnValue(new Promise((_resolve, reject) => (fail = reject)));
    const background = provider.getAccessToken();
    await until(() => ssoSilent.mock.calls.length > 0, 'ssoSilent');

    const click = provider.signInInteractive();
    await new Promise(resolve => setTimeout(resolve, 100)); // inside the click's wait for silent sign-in
    expect(popups).toHaveLength(0);
    fail(new Error('login_required'));
    expect(await background).toBe('');
    await until(() => !!popups[0]?.url, "the click's popup");
    completeSignIn(popups[0], USER);

    expect(await click).toEqual({ ok: true });
    // One window.open: a second one would have no user activation left, and the browser would block it.
    expect(popups).toHaveLength(1);
  });

  it('the user abandons the popup and goes on without signing in: nobody keeps waiting for it', async () => {
    const { provider } = await signedOutProvider();
    const pageLoad = provider.getAccessToken();
    await until(() => !!popups[0]?.url, 'the page-load popup');
    if (!V5) {
      popups[0].close();
      expect(await pageLoad).toBe('');
    }
    const click = provider.signInInteractive();
    const opened = V5 ? 2 : popups.length + 1;
    await until(() => !!popups[opened - 1]?.url, "the click's popup");

    provider.stopWaitingForPopup();

    expect(await click).toEqual({ ok: false, failure: 'failed' });
    expect(await pageLoad).toBe('');
    // A new request runs its silent steps and answers; it neither joins the old popup nor opens another.
    expect(await provider.getAccessToken()).toBe('');
    expect(popups).toHaveLength(opened);

    // The user finishes in that window after all: the next request finds the sign-in.
    completeSignIn(popups[opened - 1], USER);
    await until(() => provider.popupInProgress() === null, 'the popup to end');
    expect(await provider.getAccessToken()).toBe(accessTokenFor(USER));
  });

  /** The user clicked Sign in and then went on without it; the click's window (number 1) is still open. */
  async function abandonedClick() {
    const { provider } = await signedOutProvider();
    const release = provider.holdAutomaticPopups(); // as the sign-in screen does on "Continue"
    const first = provider.signInInteractive();
    await until(() => !!popups[0]?.url, 'the first popup');
    provider.stopWaitingForPopup();
    expect(await first).toEqual({ ok: false, failure: 'failed' });
    return { provider, release };
  }

  onV3V4(
    'after stopWaitingForPopup(), a click while that window is open is "busy", and the window still signs in',
    async () => {
      const { provider } = await abandonedClick();

      expect(await provider.signInInteractive()).toEqual({ ok: false, failure: 'busy' });
      expect(popups).toHaveLength(1);

      completeSignIn(popups[0], USER);
      await until(() => provider.popupInProgress() === null, 'the popup to end');
      expect(await tokenUser(provider)).toBe(USER);
      expect(popups).toHaveLength(1);
    }
  );

  onV3V4(
    'a click that is waiting for a silent run when stopWaitingForPopup() is called signs in as usual',
    async () => {
      const { provider } = await signedOutProvider();
      void provider.getAccessToken();
      const click = provider.signInInteractive();
      provider.stopWaitingForPopup(); // no popup is open yet, so this changes nothing
      await until(() => !!popups[0]?.url, "the click's popup");
      completeSignIn(popups[0], USER);
      expect(await click).toEqual({ ok: true });
    }
  );

  onV5(
    'after stopWaitingForPopup(), a click opens its own window, and the late end of the first changes nothing',
    async () => {
      const { provider } = await abandonedClick();

      const second = provider.signInInteractive();
      await until(() => !!popups[1]?.url, 'the second popup');
      completeSignIn(popups[1], USER);
      expect(await second).toEqual({ ok: true });

      popups[0].close();
      if (bridgeOf(popups[0])) completeSignIn(popups[0], OTHER);
      await new Promise(resolve => setTimeout(resolve, 50));
      expect(await tokenUser(provider)).toBe(USER);
      expect(popups).toHaveLength(2);
    }
  );

  it('stopWaitingForPopup() leaves a silent run alone when no popup is open', async () => {
    const { provider } = await signedOutProvider();
    const release = provider.holdAutomaticPopups();
    const silent = provider.getAccessToken();
    provider.stopWaitingForPopup();
    expect(provider.getAccessToken()).toStrictEqual(expect.any(Promise));
    expect(await silent).toBe('');
    expect(popups).toHaveLength(0);
    release();
  });

  it('while the host holds automatic popups, getAccessToken() stays silent and a click still works', async () => {
    const { provider, strategy } = await signedOutProvider();
    const release = provider.holdAutomaticPopups();

    expect(await provider.getAccessToken()).toBe('');
    expect(popups).toHaveLength(0);

    const click = provider.signInInteractive();
    await until(() => !!popups[0]?.url, "the click's popup");
    completeSignIn(popups[0], USER);
    expect(await click).toEqual({ ok: true });

    provider.clearAllCaches();
    await until(() => strategy.getMsalInstance()!.getAllAccounts().length === 0, 'the MSAL cache to clear');
    release();
    release(); // releasing twice must not cancel somebody else's hold
    const releaseOther = provider.holdAutomaticPopups();
    expect(await provider.getAccessToken()).toBe('');
    expect(popups).toHaveLength(1);
    releaseOther();
    const automatic = provider.getAccessToken();
    await until(() => !!popups[1]?.url, 'the automatic popup, after the hold');
    completeSignIn(popups[1], USER);
    expect(await automatic).toBe(accessTokenFor(USER));
  });

  describe('while a page shows its Sign in button (allowFirst): one popup may open by itself', () => {
    /** The page's one automatic popup, with the button showing. */
    async function automaticPopup() {
      const { provider, strategy } = await signedOutProvider();
      provider.holdAutomaticPopups({ allowFirst: true });
      const background = provider.getAccessToken();
      await until(() => (V5 ? !!bridgeOf(popups[0]) : !!popups[0]?.url), 'the automatic popup');
      return { provider, strategy, background };
    }
    /** A click opens popup number `count` at once and signs the user in. */
    async function clickSignsIn(provider: SpaarkeAuthProvider, count: number): Promise<void> {
      const click = provider.signInInteractive();
      await until(() => !!popups[count - 1]?.url, "the click's popup");
      completeSignIn(popups[count - 1], USER);
      expect(await click).toEqual({ ok: true });
      expect(await tokenUser(provider)).toBe(USER);
      expect(popups).toHaveLength(count);
    }

    it('the user signs in there: the waiting request gets the token, with no click', async () => {
      const { provider, background } = await automaticPopup();

      completeSignIn(popups[0], USER);

      expect(await background).toBe(accessTokenFor(USER));
      expect(await tokenUser(provider)).toBe(USER);
      expect(popups).toHaveLength(1);
    });

    it('the browser blocks it: that was the one; no request tries again, and a click works at once', async () => {
      const { provider } = await signedOutProvider();
      provider.holdAutomaticPopups({ allowFirst: true });
      (window.open as jest.Mock).mockImplementationOnce(() => null);
      expect(await provider.getAccessToken()).toBe('');
      expect(window.open).toHaveBeenCalledTimes(1);

      expect(await provider.getAccessToken()).toBe('');
      expect(window.open).toHaveBeenCalledTimes(1);
      await clickSignsIn(provider, 1);
    });

    onV3V4('the user closes it: no other opens by itself, and a click works at once', async () => {
      const { provider, background } = await automaticPopup();
      popups[0].close();
      expect(await background).toBe('');

      expect(await provider.getAccessToken()).toBe('');
      expect(popups).toHaveLength(1);
      await clickSignsIn(provider, 2);
    });

    onV5('closed and timed out: no other opens by itself, and a click works at once', async () => {
      jest.useFakeTimers({ advanceTimers: true });
      try {
        const { provider, strategy, background } = await automaticPopup();
        popups[0].close(); // not noticed: MSAL waits for its whole limit
        await jest.advanceTimersByTimeAsync(POPUP_BRIDGE_TIMEOUT_MS + 1000);
        expect(await background).toBe('');
        await until(() => strategy.popupInProgress() === null, 'MSAL to give the popup up');

        expect(await provider.getAccessToken()).toBe('');
        expect(popups).toHaveLength(1);
        await clickSignsIn(provider, 2);
      } finally {
        jest.useRealTimers();
      }
    });

    /** The click's popup ends without a sign-in: closed on 3/4; on 5, which does not notice that, refused by Entra. */
    function abandon(popup: FakePopup): void {
      if (!V5) {
        popup.close();
        return;
      }
      const state = new URL(popup.url).searchParams.get('state') ?? '';
      const payload = `#error=access_denied&error_description=cancelled&state=${encodeURIComponent(state)}`;
      bridgeOf(popup)!.onmessage!({ data: { v: 1, payload } });
    }
    const popupReady = (index: number): boolean => (V5 ? !!bridgeOf(popups[index]) : !!popups[index]?.url);

    it('a click that fails uses it up: no popup opens by itself afterwards, and the next click works at once', async () => {
      const { provider } = await signedOutProvider();
      provider.holdAutomaticPopups({ allowFirst: true });
      const click = provider.signInInteractive();
      await until(() => popupReady(0), "the click's popup");
      abandon(popups[0]);
      expect(await click).toEqual({ ok: false, failure: 'failed' });

      const background = provider.getAccessToken();
      await Promise.race([background, until(() => popups.length > 1, 'another popup').catch(() => undefined)]);

      expect(popups).toHaveLength(1);
      expect(await background).toBe('');
      await clickSignsIn(provider, 2);
    });

    it('so does a click that took over from a slow silent sign-in', async () => {
      const { provider, strategy } = await signedOutProvider();
      provider.holdAutomaticPopups({ allowFirst: true });
      let fail!: (e: Error) => void;
      jest
        .spyOn(strategy.getMsalInstance()!, 'ssoSilent')
        .mockReturnValueOnce(new Promise((_resolve, reject) => (fail = reject)));
      void provider.getAccessToken();
      const click = provider.signInInteractive(); // not 'busy' after its one second: no popup is open, so it goes ahead
      await until(() => popupReady(0), "the click's popup");
      abandon(popups[0]);
      expect(await click).toEqual({ ok: false, failure: 'failed' });
      fail(new Error('timed out'));

      const background = provider.getAccessToken();
      await Promise.race([background, until(() => popups.length > 1, 'another popup').catch(() => undefined)]);

      expect(popups).toHaveLength(1);
      expect(await background).toBe('');
    });

    onV5("a click's popup that times out uses it up too", async () => {
      jest.useFakeTimers({ advanceTimers: true });
      try {
        const { provider } = await signedOutProvider();
        provider.holdAutomaticPopups({ allowFirst: true });
        const click = provider.signInInteractive();
        await until(() => popupReady(0), "the click's popup");
        popups[0].close();
        await jest.advanceTimersByTimeAsync(POPUP_BRIDGE_TIMEOUT_MS + 1000);
        expect(await click).toEqual({ ok: false, failure: 'failed' });

        const background = provider.getAccessToken();
        await Promise.race([background, until(() => popups.length > 1, 'another popup').catch(() => undefined)]);

        expect(popups).toHaveLength(1);
        expect(await background).toBe('');
      } finally {
        jest.useRealTimers();
      }
    });

    it('without the hold (no Sign in button), a popup still opens by itself after a click that failed', async () => {
      const { provider } = await signedOutProvider();
      const click = provider.signInInteractive();
      await until(() => popupReady(0), "the click's popup");
      abandon(popups[0]);
      expect(await click).toEqual({ ok: false, failure: 'failed' });

      const background = provider.getAccessToken();
      await until(() => popupReady(1), 'the automatic popup');
      completeSignIn(popups[1], USER);

      expect(await background).toBe(accessTokenFor(USER));
    });

    it('one that opened before the button showed counts too', async () => {
      const { provider } = await signedOutProvider();
      (window.open as jest.Mock).mockImplementationOnce(() => null);
      expect(await provider.getAccessToken()).toBe('');
      provider.holdAutomaticPopups({ allowFirst: true });

      expect(await provider.getAccessToken()).toBe('');

      expect(window.open).toHaveBeenCalledTimes(1);
    });

    it('silent sign-in fails while a click waits for it: the click opens the only popup, the unused one does not', async () => {
      const { provider, strategy } = await signedOutProvider();
      provider.holdAutomaticPopups({ allowFirst: true });
      let fail!: (e: Error) => void;
      const ssoSilent = jest
        .spyOn(strategy.getMsalInstance()!, 'ssoSilent')
        .mockReturnValueOnce(new Promise((_resolve, reject) => (fail = reject)));
      const background = provider.getAccessToken();
      await until(() => ssoSilent.mock.calls.length > 0, 'ssoSilent');

      const click = provider.signInInteractive();
      await new Promise(resolve => setTimeout(resolve, 100)); // inside the click's wait for silent sign-in
      fail(new Error('login_required'));
      expect(await background).toBe('');
      await until(() => !!popups[0]?.url, "the click's popup");
      const whileRunning = strategy.acquire(); // past the cache, which would share the click's own result
      expect((await whileRunning).accessToken).toBe('');
      completeSignIn(popups[0], USER);

      expect(await click).toEqual({ ok: true });
      expect(popups).toHaveLength(1);
    });

    onV3V4(
      'a click while it is open answers busy and opens nothing; once it is closed, a click works at once',
      async () => {
        const { provider, background } = await automaticPopup();

        expect(await provider.signInInteractive()).toEqual({ ok: false, failure: 'busy' });
        expect(popups).toHaveLength(1);
        expect(popups[0].closed).toBe(false);

        popups[0].close();
        expect(await background).toBe('');
        await clickSignsIn(provider, 2);
      }
    );

    onV3V4('a click that answered busy does not spoil it: the user can still sign in there', async () => {
      const { provider, background } = await automaticPopup();
      expect(await provider.signInInteractive()).toEqual({ ok: false, failure: 'busy' });

      completeSignIn(popups[0], USER);

      expect(await background).toBe(accessTokenFor(USER));
      expect(await tokenUser(provider)).toBe(USER);
    });

    onV5('a click while it is open replaces it at once, and the waiting request gets the token too', async () => {
      const { provider, background } = await automaticPopup();

      await clickSignsIn(provider, 2);

      expect(await background).toBe(accessTokenFor(USER));
    });
  });

  describe("acquire()'s own popup, on a page with no Sign in button", () => {
    beforeEach(() => jest.useFakeTimers({ advanceTimers: true }));
    afterEach(() => jest.useRealTimers());

    onV5(
      'closed by the user: requests stop waiting after a minute; later ones fail at once, with no popup',
      async () => {
        const { provider } = await signedOutProvider();
        const pending = provider.getAccessToken();
        await until(() => !!bridgeOf(popups[0]), 'the page-load popup');
        const first = settled(pending);
        popups[0].close();
        const joined = settled(provider.getAccessToken());

        await jest.advanceTimersByTimeAsync(POPUP_CALLER_WAIT_MS - 2000);
        expect(first()).toBe(false);
        await jest.advanceTimersByTimeAsync(3000);
        expect([first(), joined()]).toEqual([true, true]);
        expect(await pending).toBe('');

        // The popup may still be in use, although MSAL's lock is gone: no second window, and no waiting either.
        expect(bridgeOf(popups[0])).toBeDefined();
        const started = Date.now();
        expect(await provider.getAccessToken()).toBe('');
        expect(Date.now() - started).toBeLessThan(1000);
        expect(popups).toHaveLength(1);
      }
    );

    onV5('finished after requests stopped waiting: the next request gets the token, with no second popup', async () => {
      const { provider, strategy } = await signedOutProvider();
      const pending = provider.getAccessToken();
      await until(() => !!bridgeOf(popups[0]), 'the page-load popup');
      await jest.advanceTimersByTimeAsync(3 * 60 * 1000);
      expect(await pending).toBe('');

      completeSignIn(popups[0], USER);
      await until(() => strategy.getMsalInstance()!.getAllAccounts().length === 1, 'MSAL to cache the account');
      await until(() => strategy.popupInProgress() === null, 'the popup to end');

      expect(await tokenUser(provider)).toBe(USER);
      expect(popups).toHaveLength(1);
    });

    onV5('after requests stopped waiting, a click still replaces the popup at once', async () => {
      const { provider } = await signedOutProvider();
      const pending = provider.getAccessToken();
      await until(() => !!bridgeOf(popups[0]), 'the page-load popup');
      await jest.advanceTimersByTimeAsync(POPUP_CALLER_WAIT_MS + 1000);
      expect(await pending).toBe('');

      const click = provider.signInInteractive();
      await until(() => !!popups[1]?.url, "the click's popup");
      completeSignIn(popups[1], USER);

      expect(await click).toEqual({ ok: true });
    });

    // One lock per tab, shared by every page and msal-browser version: pages on 2 to 4 cannot get past it.
    describe('the lock it takes from the other pages in the tab', () => {
      const LOCK = 'msal.interaction.status';
      const OTHER_PAGE = 'held by another page';

      onV5('is given back after a minute, as with the MSAL default; the popup can still be finished', async () => {
        const { provider, strategy } = await signedOutProvider();
        const pending = provider.getAccessToken();
        await until(() => !!bridgeOf(popups[0]), 'the page-load popup');
        await jest.advanceTimersByTimeAsync(POPUP_CALLER_WAIT_MS - 2000);
        expect(sessionStorage.getItem(LOCK)).not.toBeNull();
        await jest.advanceTimersByTimeAsync(3000);
        expect(sessionStorage.getItem(LOCK)).toBeNull();
        expect(await pending).toBe('');

        completeSignIn(popups[0], USER);
        await until(() => strategy.popupInProgress() === null, 'the popup to end');
        expect(await tokenUser(provider)).toBe(USER);
        expect(popups).toHaveLength(1);
      });

      onV5('is given back when the page is closed first', async () => {
        const { provider } = await signedOutProvider();
        void provider.getAccessToken();
        await until(() => !!bridgeOf(popups[0]), 'the page-load popup');
        expect(sessionStorage.getItem(LOCK)).not.toBeNull();

        window.dispatchEvent(new Event('pagehide'));

        expect(sessionStorage.getItem(LOCK)).toBeNull();
      });

      onV5("a popup that has ended drops no other page's lock", async () => {
        const { provider } = await signedOutProvider();
        const pending = provider.getAccessToken();
        await until(() => !!bridgeOf(popups[0]), 'the page-load popup');
        completeSignIn(popups[0], USER);
        expect(await pending).toBe(accessTokenFor(USER));

        sessionStorage.setItem(LOCK, OTHER_PAGE);
        await jest.advanceTimersByTimeAsync(POPUP_CALLER_WAIT_MS + 1000);
        window.dispatchEvent(new Event('pagehide'));

        expect(sessionStorage.getItem(LOCK)).toBe(OTHER_PAGE);
      });

      onV5("a replaced popup that never ends drops no other page's lock", async () => {
        const { provider } = await signedOutProvider();
        for (let i = 0; i < 3; i++) {
          void provider.signInInteractive();
          // eslint-disable-next-line no-await-in-loop
          await until(() => !!bridgeOf(popups[i]), `popup ${i + 1}`);
        }
        const last = provider.getAccessToken();
        completeSignIn(popups[2], USER);
        expect(await last).toBe(accessTokenFor(USER));

        sessionStorage.setItem(LOCK, OTHER_PAGE);
        await jest.advanceTimersByTimeAsync(POPUP_CALLER_WAIT_MS + 1000);
        window.dispatchEvent(new Event('pagehide'));

        expect(sessionStorage.getItem(LOCK)).toBe(OTHER_PAGE);
      });

      onV3V4('stays while a popup on 3/4 is in use, however long', async () => {
        const { provider } = await signedOutProvider();
        const pending = provider.getAccessToken();
        await until(() => !!popups[0]?.url, 'the page-load popup');
        jest.advanceTimersByTime(3 * 60 * 1000);
        window.dispatchEvent(new Event('pagehide'));
        expect(sessionStorage.getItem(LOCK)).not.toBeNull();

        popups[0].close();
        await jest.advanceTimersByTimeAsync(100);
        expect(await pending).toBe('');
      });
    });

    onV3V4('3 minutes of MFA: the request that opened the popup still gets the token (no limit on 3/4)', async () => {
      const { provider } = await signedOutProvider();
      const pending = provider.getAccessToken();
      await until(() => !!popups[0]?.url, 'the page-load popup');
      const done = settled(pending);
      jest.advanceTimersByTime(3 * 60 * 1000); // synchronous: MSAL polls the window every 30 ms
      await jest.advanceTimersByTimeAsync(0);
      expect(done()).toBe(false);

      completeSignIn(popups[0], USER);

      expect(await pending).toBe(accessTokenFor(USER));
    });
  });

  describe('logout()', () => {
    let loggedOut: () => boolean;

    /** Signed in through a click, then signing out: `popups[1]` is the sign-out window. Resolves when logout() does. */
    async function signingOut(): Promise<void> {
      const { provider } = await signedOutProvider();
      const click = provider.signInInteractive();
      await until(() => !!popups[0]?.url, 'the sign-in popup');
      completeSignIn(popups[0], USER);
      expect(await click).toEqual({ ok: true });
      const done = provider.logout();
      loggedOut = settled(done);
      return done;
    }

    beforeEach(() => jest.useFakeTimers({ advanceTimers: true }));
    afterEach(() => jest.useRealTimers());

    it('the user closes the sign-out window: logout() ends within about a minute, signed out here', async () => {
      const done = signingOut();
      await until(() => !!popups[1]?.url, 'the sign-out popup');
      popups[1].close();
      for (let i = 0; i < 65 && !loggedOut(); i++) {
        // eslint-disable-next-line no-await-in-loop
        await jest.advanceTimersByTimeAsync(1000);
      }

      expect(loggedOut()).toBe(true);
      await done;
      expect(Object.keys(localStorage).filter(k => k.includes(USER))).toEqual([]);
    });

    onLatestV5('a slow sign-out is not cut short: the window stays open and MSAL still listens to it', async () => {
      const done = signingOut();
      await until(() => !!bridgeOf(popups[1]), 'MSAL to wait for the sign-out window');
      await jest.advanceTimersByTimeAsync(POPUP_CALLER_WAIT_MS - 5000);
      expect(loggedOut()).toBe(false);
      await jest.advanceTimersByTimeAsync(10_000);
      await done;

      expect(popups[1].closed).toBe(false);
      expect(bridgeOf(popups[1])).toBeDefined();
      // Other pages in the tab may open a popup again (`limitMsal5PopupLock`).
      expect(sessionStorage.getItem('msal.interaction.status')).toBeNull();
    });

    onLatestV5('a sign-out the user completes ends logout() at once', async () => {
      const done = signingOut();
      await until(() => !!bridgeOf(popups[1]), 'MSAL to wait for the sign-out window');
      expect(loggedOut()).toBe(false);
      const { searchParams } = new URL(popups[1].url);
      bridgeOf(popups[1])!.onmessage!({ data: { v: 1, payload: `#state=${searchParams.get('state')}` } });

      await done;
    });
  });

  onV3V4(
    'a second click while the popup is open does not open another: it answers busy, and the first still signs in',
    async () => {
      const { provider } = await signedOutProvider();
      const first = provider.signInInteractive();
      await until(() => !!popups[0]?.url, 'the popup');

      expect(await provider.signInInteractive()).toEqual({ ok: false, failure: 'busy' });
      expect(popups).toHaveLength(1);

      completeSignIn(popups[0], USER);
      expect(await first).toEqual({ ok: true });
    }
  );
});
