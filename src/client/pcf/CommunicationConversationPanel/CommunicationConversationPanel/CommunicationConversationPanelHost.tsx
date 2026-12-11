/**
 * CommunicationConversationPanelHost — top-level React wrapper for the virtual
 * PCF. Theme resolution + FluentProvider (mirrors the sibling
 * `CommunicationTimelineRegardingHost`, task 021). The host `FluentProvider`
 * owns light/dark (ADR-021, NFR-04) — dark mode passes through to the preview,
 * every `<MessageQuickView/>` popover, and the conversation modal (all Fluent v9
 * semantic tokens, no hardcoded colors).
 */

import * as React from 'react';
import { FluentProvider } from '@fluentui/react-components';
import { usePcfTheme } from '@spaarke/ui-components/dist/pcf-safe';
import { IInputs } from './generated/ManifestTypes';
import { CommunicationConversationPanelApp } from './CommunicationConversationPanelApp';

export interface ICommunicationConversationPanelHostProps {
  context: ComponentFramework.Context<IInputs>;
  version: string;
}

export const CommunicationConversationPanelHost: React.FC<ICommunicationConversationPanelHostProps> = ({
  context,
  version,
}) => {
  const { theme, colorSchemeClassName } = usePcfTheme(context);

  return (
    <FluentProvider theme={theme} className={colorSchemeClassName} style={{ height: '100%', width: '100%' }}>
      <CommunicationConversationPanelApp context={context} version={version} />
    </FluentProvider>
  );
};
