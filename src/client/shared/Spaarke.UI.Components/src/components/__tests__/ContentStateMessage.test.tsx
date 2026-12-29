/** ContentStateMessage — the two messages, and where "Try again" is offered. */
import * as React from 'react';
import { fireEvent, render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ContentStateMessage } from '../ContentStateMessage';

const renderMessage = (ui: React.ReactElement) => render(<FluentProvider theme={webLightTheme}>{ui}</FluentProvider>);

describe('ContentStateMessage', () => {
  it('says that content is no longer available, without offering another attempt', () => {
    renderMessage(<ContentStateMessage state="unavailable" onTryAgain={jest.fn()} />);
    expect(screen.getByRole('status')).toHaveTextContent(/^This content is no longer available to you$/);
    expect(screen.queryByRole('button')).toBeNull();
  });

  it('offers another attempt after a passing fault, and disables the button while one is under way', () => {
    const onTryAgain = jest.fn();
    const { unmount } = renderMessage(<ContentStateMessage state="try-again" onTryAgain={onTryAgain} />);
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(onTryAgain).toHaveBeenCalledTimes(1);
    unmount();

    renderMessage(<ContentStateMessage state="try-again" onTryAgain={onTryAgain} isTrying />);
    expect(screen.getByRole('button', { name: 'Try again' })).toBeDisabled();
  });
});
