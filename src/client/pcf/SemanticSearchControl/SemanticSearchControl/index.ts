import { IInputs, IOutputs } from './generated/ManifestTypes';
import * as React from 'react';
import { FluentProvider } from '@fluentui/react-components';
import { PcfThemeHost, PCF_HOST_PROVIDER_STYLE } from '@spaarke/ui-components/dist/utils/pcfThemeHost';
import { getColorSchemeClassName } from '@spaarke/ui-components/dist/utils/themeStorage';
import { SemanticSearchControl as SemanticSearchControlComponent } from './SemanticSearchControl';
import { ISemanticSearchControlProps } from './types';

/**
 * SemanticSearchControl PCF Control
 *
 * Provides semantic document search with natural language queries and filters.
 * Integrates with the BFF Semantic Search API.
 *
 * Authentication configuration is resolved at runtime from Dataverse environment
 * variables (sprk_BffApiBaseUrl, sprk_MsalClientId, sprk_BffApiAppId, sprk_TenantId)
 * and PCF manifest parameters. No hardcoded CLIENT_ID or BFF URL in source.
 *
 * Follows:
 * - ADR-006: PCF for all custom UI
 * - ADR-021: Fluent UI v9 with dark mode support
 * - ADR-022: React 16 APIs with platform libraries
 */
export class SemanticSearchControl implements ComponentFramework.ReactControl<IInputs, IOutputs> {
  private notifyOutputChanged: () => void;
  private selectedDocumentId: string | undefined;
  private _themeHost: PcfThemeHost;
  private _context: ComponentFramework.Context<IInputs>;

  constructor() {
    // Constructor - initialization happens in init()
  }

  /**
   * Initialize the control instance.
   * Resolves auth configuration from Dataverse environment variables at runtime.
   */
  public init(
    context: ComponentFramework.Context<IInputs>,
    notifyOutputChanged: () => void,
    state: ComponentFramework.Dictionary
  ): void {
    this.notifyOutputChanged = notifyOutputChanged;
    this._context = context;

    // Resolve the initial theme and follow live theme changes (shared PCF theme host).
    // A theme change forces a re-render via notifyOutputChanged.
    this._themeHost = new PcfThemeHost(context, () => this.notifyOutputChanged());

    // Auth initialization is handled inside the React component (SemanticSearchControl.tsx)
    // via useEffect + useState. This allows the component to re-render itself when auth
    // completes, without depending on notifyOutputChanged() triggering updateView().
  }

  /**
   * Called when any value in the property bag has changed.
   * Returns a React element (ReactControl pattern - ADR-022).
   *
   * Wraps content in FluentProvider with theme from context.
   */
  public updateView(context: ComponentFramework.Context<IInputs>): React.ReactElement {
    // Update context reference and re-resolve theme
    this._context = context;
    const theme = this._themeHost.refresh(context);

    // Create props for the main component
    const props: ISemanticSearchControlProps = {
      context,
      notifyOutputChanged: this.notifyOutputChanged,
      onDocumentSelect: this.handleDocumentSelect.bind(this),
      isDarkMode: this._themeHost.isDark,
    };

    // Create the main SemanticSearchControl component
    const content = React.createElement(SemanticSearchControlComponent, props);

    // Wrap in FluentProvider with resolved theme (ADR-021).
    // Explicit width/height/flex ensure the provider fills the PCF-allocated container.
    return React.createElement(
      FluentProvider,
      { theme, className: getColorSchemeClassName(), style: PCF_HOST_PROVIDER_STYLE },
      content
    );
  }

  /**
   * Handle document selection from search results.
   * Updates the output property for Power Apps consumption.
   */
  private handleDocumentSelect(documentId: string): void {
    this.selectedDocumentId = documentId;
    this.notifyOutputChanged();
  }

  /**
   * Return output properties for Power Apps binding.
   */
  public getOutputs(): IOutputs {
    return {
      selectedDocumentId: this.selectedDocumentId,
    };
  }

  /**
   * Cleanup when control is removed from DOM.
   */
  public destroy(): void {
    // Clean up theme listener
    this._themeHost?.dispose();
  }
}
