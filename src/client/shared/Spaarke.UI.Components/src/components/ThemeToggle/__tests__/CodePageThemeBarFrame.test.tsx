/**
 * CodePageThemeBarFrame.test -- the full-page frame shared by EmailPage, CommunicationReconciliation, RuleReview and DailyBriefing (#3052).
 *
 * Must-fire: the frame renders exactly one Light/Dark toggle, above its children, and the children are inside it.
 */
import * as React from 'react';
import { render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { CodePageThemeBarFrame } from '../CodePageThemeBarFrame';

// The toggle's accessible name starts "Current theme:" (ThemeToggle.tsx).
const TOGGLE_NAME = /theme/i;

describe('CodePageThemeBarFrame', () => {
  it('renders one theme toggle above the children', () => {
    render(
      <FluentProvider theme={webLightTheme}>
        <CodePageThemeBarFrame>
          <div data-testid="content">page</div>
        </CodePageThemeBarFrame>
      </FluentProvider>
    );

    const toggles = screen.getAllByRole('button', { name: TOGGLE_NAME });
    expect(toggles).toHaveLength(1);
    const content = screen.getByTestId('content');
    expect(content.textContent).toBe('page');
    expect(toggles[0].compareDocumentPosition(content) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });
});
