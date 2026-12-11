/**
 * CommunicationConnectionsHost — top-level React wrapper for the virtual PCF.
 *
 * Owns the lifecycle that a virtual control returns from updateView():
 *  - Live theme via usePcfTheme (follows a theme change without reload, FR-16, ADR-021)
 *  - Read-only mode resolution (manifest `readOnly` prop OR `mode.isControlDisabled`)
 *  - FluentProvider + CommunicationConnectionsApp composition
 *
 * Mirrors RegardingResolverHost (the proven pattern on this same OOB form).
 */

import * as React from 'react';
import { useMemo } from 'react';
import { FluentProvider } from '@fluentui/react-components';
import { usePcfTheme } from '@spaarke/ui-components/dist/pcf-safe';
import { IInputs } from './generated/ManifestTypes';
import { CommunicationConnectionsApp } from './CommunicationConnectionsApp';

export interface ICommunicationConnectionsHostProps {
  context: ComponentFramework.Context<IInputs>;
  version: string;
}

/**
 * Resolve read-only mode: explicit `readOnly` manifest prop OR the host form /
 * control being non-editable (`context.mode.isControlDisabled` — true on
 * read-only forms and for users lacking Write privilege).
 */
function resolveReadOnly(context: ComponentFramework.Context<IInputs>): boolean {
  const explicit = context.parameters.readOnly?.raw === true;
  const inheritedDisabled = Boolean((context.mode as { isControlDisabled?: boolean }).isControlDisabled);
  return explicit || inheritedDisabled;
}

export const CommunicationConnectionsHost: React.FC<ICommunicationConnectionsHostProps> = ({ context, version }) => {
  const { theme, colorSchemeClassName } = usePcfTheme(context);
  const readOnly = useMemo(() => resolveReadOnly(context), [context]);

  return (
    <FluentProvider theme={theme} className={colorSchemeClassName} style={{ height: '100%', width: '100%' }}>
      <CommunicationConnectionsApp context={context} readOnly={readOnly} version={version} />
    </FluentProvider>
  );
};
