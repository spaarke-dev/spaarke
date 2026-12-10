/**
 * wizardLaunchers.handOff.test — the form-level hand-off contract (spaarke-mda-darkmode-theme-r3 task 060; FR-20;
 * spike A answer 1).
 *
 * The form-level host publishes ONE opener on its own window; ribbon scripts and VisualHost read it from `window.top`.
 * This file pins the opener's contract with a fake registered host (no React): publish / unpublish, first publisher
 * wins, `not-handled` for anything the host cannot open (never swallowed), `busy` while a wizard is open, `closed` only
 * when the wizard closes, and no member besides `version` and `open` (no token, ADR-028).
 * `InAppWizardHost.formHost.test.tsx` drives the same opener into the real host.
 *
 * Classification (ADR-038 §7): MAINTAIN — the cross-bundle launch contract the ribbon scripts depend on.
 */
import {
  IN_APP_WIZARD_OPENER_GLOBAL,
  publishInAppWizardOpener,
  registerInAppWizardHost,
  type IPublishedInAppWizardOpener,
  type InAppWizardRequest,
} from '../wizardLaunchers';

function readOpener(win: Window = window): IPublishedInAppWizardOpener | undefined {
  return (win as unknown as Record<string, IPublishedInAppWizardOpener | undefined>)[IN_APP_WIZARD_OPENER_GLOBAL];
}

/** A fake host: records requests; each open stays pending until `closeLast()`; `busy` mimics a second launch. */
function fakeHost(supported: Parameters<typeof registerInAppWizardHost>[1] = undefined) {
  const requests: InAppWizardRequest[] = [];
  const pending: Array<() => void> = [];
  let open = false;
  const unregister = registerInAppWizardHost(request => {
    if (open) return Promise.resolve({ busy: true as const });
    open = true;
    requests.push(request);
    return new Promise<void>(resolve => {
      pending.push(() => {
        open = false;
        resolve();
      });
    });
  }, supported);
  return { requests, closeLast: () => pending.pop()?.(), unregister };
}

let unpublish: (() => void) | null = null;
let host: ReturnType<typeof fakeHost> | null = null;

afterEach(() => {
  unpublish?.();
  unpublish = null;
  host?.unregister();
  host = null;
  delete (window as unknown as Record<string, unknown>)[IN_APP_WIZARD_OPENER_GLOBAL];
});

describe('publishInAppWizardOpener — publish and unpublish', () => {
  it('publishes { version: 1, open, isAlive } on the window and nothing else (no token, ADR-028)', () => {
    unpublish = publishInAppWizardOpener(window);
    const opener = readOpener();
    expect(unpublish).toEqual(expect.any(Function));
    expect(opener).toBeDefined();
    expect(Object.keys(opener as object).sort()).toEqual(['isAlive', 'open', 'version']);
    expect(opener?.isAlive()).toBe(true);
    expect(opener?.version).toBe(1);
    expect(Object.isFrozen(opener)).toBe(true);
  });

  it('unpublish removes the opener (no opener → the ribbon script uses navigateTo)', () => {
    unpublish = publishInAppWizardOpener(window);
    unpublish?.();
    unpublish = null;
    expect(readOpener()).toBeUndefined();
    expect(IN_APP_WIZARD_OPENER_GLOBAL in window).toBe(false);
  });

  it('a second publish on the same window does not replace the first, and returns null', () => {
    unpublish = publishInAppWizardOpener(window);
    const first = readOpener();
    expect(publishInAppWizardOpener(window)).toBeNull();
    expect(readOpener()).toBe(first);
  });

  it('a stale unpublish never removes an opener another host published afterwards', () => {
    const firstUnpublish = publishInAppWizardOpener(window);
    firstUnpublish?.();
    unpublish = publishInAppWizardOpener(window);
    const second = readOpener();
    firstUnpublish?.();
    expect(readOpener()).toBe(second);
  });
});

describe('the published opener — routing through the registered host', () => {
  it('opens a supported wizard with the launch data and resolves "closed" only when it closes', async () => {
    host = fakeHost();
    unpublish = publishInAppWizardOpener(window);
    let status: string | undefined;
    void readOpener()!
      .open('sprk_createeventwizard', 'entityType=sprk_matter&entityId=abc')
      .then(s => {
        status = s;
      });
    await Promise.resolve();
    expect(host.requests).toEqual([
      { webresourceName: 'sprk_createeventwizard', data: 'entityType=sprk_matter&entityId=abc' },
    ]);
    expect(status).toBeUndefined();

    host.closeLast();
    await new Promise(r => setTimeout(r, 0));
    expect(status).toBe('closed');
  });

  it('opens sprk_createreportcardwizard (Report Card is a default in-app name)', async () => {
    host = fakeHost();
    unpublish = publishInAppWizardOpener(window);
    const result = readOpener()!.open('sprk_createreportcardwizard', 'bffBaseUrl=x');
    await Promise.resolve();
    expect(host.requests.map(r => r.webresourceName)).toEqual(['sprk_createreportcardwizard']);
    host.closeLast();
    await expect(result).resolves.toBe('closed');
  });

  it('opens sprk_createiprightwizard (Create IP Right is a default in-app name, spaarke-ip-module-r1 task 042)', async () => {
    host = fakeHost();
    unpublish = publishInAppWizardOpener(window);
    const result = readOpener()!.open('sprk_createiprightwizard', 'ipType=patent');
    await Promise.resolve();
    expect(host.requests.map(r => r.webresourceName)).toEqual(['sprk_createiprightwizard']);
    host.closeLast();
    await expect(result).resolves.toBe('closed');
  });

  it('a second launch while one is open opens nothing and reports "busy"', async () => {
    host = fakeHost();
    unpublish = publishInAppWizardOpener(window);
    const opener = readOpener()!;
    void opener.open('sprk_createeventwizard', '');
    await expect(opener.open('sprk_createtodowizard', '')).resolves.toBe('busy');
    expect(host.requests).toHaveLength(1);
  });

  it.each([
    ['a name outside InAppWizardName', 'sprk_playbooklibrary'],
    ['an empty name', ''],
  ])('reports "not-handled" for %s and opens nothing', async (_label, name) => {
    host = fakeHost();
    unpublish = publishInAppWizardOpener(window);
    await expect(readOpener()!.open(name, 'bffBaseUrl=x')).resolves.toBe('not-handled');
    expect(host.requests).toHaveLength(0);
  });

  it('reports "not-handled" for a supported name the host has no renderer for', async () => {
    host = fakeHost(); // defaults only: no Upload / Find Similar / Workspace-layout renderer
    unpublish = publishInAppWizardOpener(window);
    await expect(readOpener()!.open('sprk_documentuploadwizard', 'entityType=sprk_matter')).resolves.toBe(
      'not-handled'
    );
    expect(host.requests).toHaveLength(0);
  });

  it('reports "not-handled" when data is not a string', async () => {
    host = fakeHost();
    unpublish = publishInAppWizardOpener(window);
    const open = readOpener()!.open as unknown as (n: unknown, d: unknown) => Promise<string>;
    await expect(open('sprk_createeventwizard', { entityId: 'x' })).resolves.toBe('not-handled');
    expect(host.requests).toHaveLength(0);
  });

  it('reports "not-handled" while no host is registered (published before auth is ready, or after unmount)', async () => {
    unpublish = publishInAppWizardOpener(window);
    await expect(readOpener()!.open('sprk_createeventwizard', '')).resolves.toBe('not-handled');

    host = fakeHost();
    host.unregister();
    host = null;
    await expect(readOpener()!.open('sprk_createeventwizard', '')).resolves.toBe('not-handled');
  });
});

describe('a stale or dead host (review round 1, finding 7)', () => {
  it('replaces an existing opener whose isAlive() is false', () => {
    let firstAlive = true;
    const firstUnpublish = publishInAppWizardOpener(window, () => firstAlive);
    const first = readOpener();
    // A live owner keeps the window.
    expect(publishInAppWizardOpener(window, () => true)).toBeNull();
    expect(readOpener()).toBe(first);

    firstAlive = false; // its provider element left the document
    unpublish = publishInAppWizardOpener(window, () => true);
    expect(unpublish).toEqual(expect.any(Function));
    expect(readOpener()).not.toBe(first);
    expect(readOpener()?.isAlive()).toBe(true);

    // The dead owner's own unpublish must not remove the new owner's opener.
    const second = readOpener();
    firstUnpublish?.();
    expect(readOpener()).toBe(second);
  });

  it('treats an opener published without isAlive (an older bundle) as alive', () => {
    (window as unknown as Record<string, unknown>)[IN_APP_WIZARD_OPENER_GLOBAL] = Object.freeze({
      version: 1,
      open: () => Promise.resolve('closed'),
    });
    expect(publishInAppWizardOpener(window)).toBeNull();
  });

  it('treats an opener whose isAlive throws as dead (and replaces it)', () => {
    publishInAppWizardOpener(window, () => {
      throw new Error('boom');
    });
    unpublish = publishInAppWizardOpener(window, () => true);
    expect(unpublish).toEqual(expect.any(Function));
  });

  it('a dead host reports "not-handled" and opens nothing, even with a host registered', async () => {
    host = fakeHost();
    let alive = true;
    unpublish = publishInAppWizardOpener(window, () => alive);
    alive = false;
    await expect(readOpener()!.open('sprk_createeventwizard', 'bffBaseUrl=x')).resolves.toBe('not-handled');
    expect(host.requests).toHaveLength(0);
  });

  it('a launch whose host dies while the wizard is open ends "not-handled"; a host destroyed on purpose ends "closed"', async () => {
    host = fakeHost();
    let alive = true;
    const unpublishOwner = publishInAppWizardOpener(window, () => alive);
    const crashed = readOpener()!.open('sprk_createeventwizard', '');
    await Promise.resolve();
    alive = false; // a render crash: the host settles the launch when it unmounts
    host.closeLast();
    await expect(crashed).resolves.toBe('not-handled');

    alive = true;
    const destroyed = readOpener()!.open('sprk_createeventwizard', '');
    await Promise.resolve();
    alive = false;
    unpublishOwner?.(); // the control's destroy: unpublish, then the host settles the launch
    host.closeLast();
    await expect(destroyed).resolves.toBe('closed');
  });
});

describe('Invoice corrections stay on navigateTo (review round 1, finding 6)', () => {
  it('reports "not-handled" for sprk_createinvoicewizard with correctionInvoiceId, and opens nothing', async () => {
    host = fakeHost();
    unpublish = publishInAppWizardOpener(window);
    await expect(
      readOpener()!.open(
        'sprk_createinvoicewizard',
        'correctionInvoiceId=aaaaaaaa-1111-4111-8111-111111111111&bffBaseUrl=x'
      )
    ).resolves.toBe('not-handled');
    await expect(
      readOpener()!.open('sprk_createinvoicewizard', 'entityType=sprk_matter&correctionInvoiceId=')
    ).resolves.toBe('not-handled');
    expect(host.requests).toHaveLength(0);
  });

  it('must not fire: a plain Invoice launch opens in-app, and correctionInvoiceId on another wizard is not special', async () => {
    host = fakeHost();
    unpublish = publishInAppWizardOpener(window);
    void readOpener()!.open('sprk_createinvoicewizard', 'entityType=sprk_matter&entityId=abc');
    await Promise.resolve();
    host.closeLast();
    void readOpener()!.open('sprk_createeventwizard', 'correctionInvoiceId=abc');
    await Promise.resolve();
    expect(host.requests.map(r => r.webresourceName)).toEqual(['sprk_createinvoicewizard', 'sprk_createeventwizard']);
  });
});
