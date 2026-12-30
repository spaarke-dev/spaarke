/**
 * The Communication* PCFs' shared loading / error / "unavailable" frame (#3096). Each shell decides WHICH notice to
 * show; these tests pin what the frame does with it: a notice replaces the content, no notice renders the content
 * (optionally in the fill wrapper) and the version footer only when a version is given.
 */
import * as React from 'react';
import { render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { PcfNotice, PcfShellFrame, PcfVersionText } from '../PcfShellFrame';

// Fluent's MessageBar measures itself with ResizeObserver, which jsdom does not implement.
class ResizeObserverStub {
  observe(): void {}
  unobserve(): void {}
  disconnect(): void {}
}
(globalThis as unknown as { ResizeObserver: typeof ResizeObserverStub }).ResizeObserver = ResizeObserverStub;

const renderFrame = (ui: React.ReactElement) => render(<FluentProvider theme={webLightTheme}>{ui}</FluentProvider>);

describe('PcfShellFrame', () => {
  it('error notice: shows the message and not the content', () => {
    renderFrame(
      <PcfShellFrame notice={{ kind: 'error', message: 'Auth failed.' }} version="1.2.3">
        <div>content</div>
      </PcfShellFrame>
    );
    expect(screen.getByText('Auth failed.')).toBeInTheDocument();
    expect(screen.queryByText('content')).not.toBeInTheDocument();
    expect(screen.queryByText('v1.2.3')).not.toBeInTheDocument();
  });

  it('info notice: shows the message and not the content', () => {
    renderFrame(
      <PcfShellFrame notice={{ kind: 'info', message: 'Unavailable here.' }}>
        <div>content</div>
      </PcfShellFrame>
    );
    expect(screen.getByText('Unavailable here.')).toBeInTheDocument();
    expect(screen.queryByText('content')).not.toBeInTheDocument();
  });

  it('loading notice: shows the spinner label and not the content', () => {
    renderFrame(
      <PcfShellFrame notice={{ kind: 'loading', label: 'Loading conversations…' }}>
        <div>content</div>
      </PcfShellFrame>
    );
    expect(screen.getByText('Loading conversations…')).toBeInTheDocument();
    expect(screen.queryByText('content')).not.toBeInTheDocument();
  });

  it('no notice: renders the content and no version footer when no version is given', () => {
    renderFrame(
      <PcfShellFrame>
        <div>content</div>
      </PcfShellFrame>
    );
    expect(screen.getByText('content')).toBeInTheDocument();
    expect(screen.queryByText(/^v\d/)).not.toBeInTheDocument();
  });

  it('no notice with a version: renders the content and the version footer', () => {
    renderFrame(
      <PcfShellFrame version="4.5.6">
        <div>content</div>
      </PcfShellFrame>
    );
    expect(screen.getByText('content')).toBeInTheDocument();
    expect(screen.getByText('v4.5.6')).toBeInTheDocument();
  });

  it('fillContent wraps the content in one extra element; without it the content is a direct child of the frame', () => {
    const { container, rerender } = renderFrame(
      <PcfShellFrame fillContent>
        <div data-testid="c">content</div>
      </PcfShellFrame>
    );
    const frameRoot = container.firstElementChild?.firstElementChild as HTMLElement;
    expect(screen.getByTestId('c').parentElement?.parentElement).toBe(frameRoot);

    rerender(
      <FluentProvider theme={webLightTheme}>
        <PcfShellFrame>
          <div data-testid="c">content</div>
        </PcfShellFrame>
      </FluentProvider>
    );
    expect(screen.getByTestId('c').parentElement).toBe(container.firstElementChild?.firstElementChild);
  });
});

describe('PcfNotice / PcfVersionText', () => {
  it('PcfNotice draws a success notice inline', () => {
    renderFrame(<PcfNotice notice={{ kind: 'success', message: 'Message sent.' }} />);
    expect(screen.getByText('Message sent.')).toBeInTheDocument();
  });

  it('PcfVersionText prefixes the version with "v"', () => {
    renderFrame(<PcfVersionText version="9.9.9" />);
    expect(screen.getByText('v9.9.9')).toBeInTheDocument();
  });
});
