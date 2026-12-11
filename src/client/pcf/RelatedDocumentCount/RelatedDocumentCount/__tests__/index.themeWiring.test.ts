/**
 * Theme wiring of the RelatedDocumentCount control class (#3095): the control calls the shared
 * `PcfThemeHost` from `@spaarke/ui-components` directly (the per-PCF `ThemeService` wrapper is gone).
 *
 * The host's behaviour (resolution, high contrast, live listener, dispose) is tested next to it in
 * `Spaarke.UI.Components/src/utils/__tests__/pcfThemeHost.test.ts`. Here: init builds the host from the
 * PCF context, a live theme change calls notifyOutputChanged, updateView passes the host's theme and dark flag
 * on, and destroy disposes it.
 */

const mockHostInstances: {
  context: unknown;
  onChange: () => void;
  theme: object;
  isDark: boolean;
  refresh: jest.Mock;
  dispose: jest.Mock;
}[] = [];

jest.mock('@spaarke/ui-components/dist/utils/pcfThemeHost', () => ({
  PCF_HOST_PROVIDER_STYLE: { width: '100%' },
  PcfThemeHost: jest.fn().mockImplementation((context: unknown, onChange: () => void) => {
    const theme = { id: 'host-theme' };
    const instance = {
      context,
      onChange,
      theme,
      isDark: true,
      refresh: jest.fn().mockReturnValue(theme),
      dispose: jest.fn(),
    };
    mockHostInstances.push(instance);
    return instance;
  }),
}));

// A stub provider: the real package needs `scheduler`, which this PCF's test install does not carry.
jest.mock('@fluentui/react-components', () => ({
  FluentProvider: 'FluentProviderStub',
}));

jest.mock('../RelatedDocumentCount', () => ({
  RelatedDocumentCount: () => null,
}));

import { FluentProvider } from '@fluentui/react-components';
import { RelatedDocumentCount } from '../index';

function makeContext(entityId?: string): ComponentFramework.Context<never> {
  return {
    page: { entityId },
    parameters: { cardTitle: { raw: 'Related' } },
  } as unknown as ComponentFramework.Context<never>;
}

describe('RelatedDocumentCount theme wiring', () => {
  beforeEach(() => {
    mockHostInstances.length = 0;
  });

  it('init builds the shared theme host from the PCF context and a live change notifies the platform', () => {
    const notify = jest.fn();
    const context = makeContext('doc-1');
    new RelatedDocumentCount().init(context as never, notify, {} as ComponentFramework.Dictionary);

    expect(mockHostInstances).toHaveLength(1);
    expect(mockHostInstances[0].context).toBe(context);
    expect(notify).not.toHaveBeenCalled();
    mockHostInstances[0].onChange();
    expect(notify).toHaveBeenCalledTimes(1);
  });

  it('updateView re-resolves the theme through the host and hands the theme and dark flag on', () => {
    const control = new RelatedDocumentCount();
    control.init(makeContext('doc-1') as never, jest.fn(), {} as ComponentFramework.Dictionary);
    const host = mockHostInstances[0];

    const nextContext = makeContext('doc-2');
    const element = control.updateView(nextContext as never);

    expect(host.refresh).toHaveBeenCalledWith(nextContext);
    expect(element.type).toBe(FluentProvider);
    expect(element.props.theme).toBe(host.theme);
    expect(element.props.style).toEqual({ width: '100%' });
    expect(element.props.children.props).toMatchObject({ documentId: 'doc-2', isDarkMode: true });
  });

  it('updateView puts the color-scheme class for the stored choice on the provider (FR-06, D-046)', () => {
    const control = new RelatedDocumentCount();
    control.init(makeContext() as never, jest.fn(), {} as ComponentFramework.Dictionary);

    localStorage.removeItem('spaarke-theme');
    expect(control.updateView(makeContext() as never).props.className).toBe('sprk-color-scheme-light');
    localStorage.setItem('spaarke-theme', 'dark');
    expect(control.updateView(makeContext() as never).props.className).toBe('sprk-color-scheme-dark');
    localStorage.removeItem('spaarke-theme');
  });

  it('destroy disposes the theme host; destroy before init does nothing (negative case)', () => {
    const control = new RelatedDocumentCount();
    expect(() => control.destroy()).not.toThrow();

    control.init(makeContext() as never, jest.fn(), {} as ComponentFramework.Dictionary);
    control.destroy();
    expect(mockHostInstances[0].dispose).toHaveBeenCalledTimes(1);
  });
});
