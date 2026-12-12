import { IInputs, IOutputs } from './generated/ManifestTypes';
import * as React from 'react';
import { FluentProvider } from '@fluentui/react-components';
import { PcfThemeHost, PCF_HOST_PROVIDER_STYLE } from '@spaarke/ui-components/dist/utils/pcfThemeHost';
import { getColorSchemeClassName } from '@spaarke/ui-components/dist/utils/themeStorage';
import { RelatedDocumentCount as RelatedDocumentCountComponent } from './RelatedDocumentCount';
import { IRelatedDocumentCountProps } from './types';

/**
 * RelatedDocumentCount PCF Control
 *
 * Displays a count of semantically related documents for the current record.
 * Uses the RelationshipCountCard shared component from @spaarke/ui-components.
 *
 * Follows:
 * - ADR-006: PCF for field-bound form controls
 * - ADR-012: Deep import from shared component library
 * - ADR-021: Fluent UI v9 with dark mode support
 * - ADR-022: React 16 APIs with platform libraries (ReactControl pattern)
 */
export class RelatedDocumentCount implements ComponentFramework.ReactControl<IInputs, IOutputs> {
  private notifyOutputChanged: () => void;
  private _themeHost: PcfThemeHost;
  private _context: ComponentFramework.Context<IInputs>;

  constructor() {
    // Constructor - initialization happens in init()
  }

  /**
   * Initialize the control instance.
   */
  public init(
    context: ComponentFramework.Context<IInputs>,
    notifyOutputChanged: () => void,
    state: ComponentFramework.Dictionary
  ): void {
    this.notifyOutputChanged = notifyOutputChanged;
    this._context = context;

    // Resolve the initial theme and follow live theme changes (shared PCF theme host)
    this._themeHost = new PcfThemeHost(context, () => this.notifyOutputChanged());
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

    // Read document ID from form context (not from bound field - field may not exist on entity)
    const pageContext = (context as unknown as { page?: { entityId?: string } }).page;
    const documentId = pageContext?.entityId ?? '';
    const cardTitle = context.parameters.cardTitle?.raw ?? undefined;

    // Create props for the main component
    // Note: tenantId and apiBaseUrl are no longer passed as props — they are
    // resolved at runtime from Dataverse environment variables inside the component.
    const props: IRelatedDocumentCountProps = {
      context,
      documentId,
      cardTitle: cardTitle || undefined,
      isDarkMode: this._themeHost.isDark,
    };

    // Create the main component
    const content = React.createElement(RelatedDocumentCountComponent, props);

    // Wrap in FluentProvider with resolved theme (ADR-021)
    return React.createElement(
      FluentProvider,
      { theme, className: getColorSchemeClassName(), style: PCF_HOST_PROVIDER_STYLE },
      content
    );
  }

  /**
   * Return output properties for Power Apps binding.
   */
  public getOutputs(): IOutputs {
    return {};
  }

  /**
   * Cleanup when control is removed from DOM.
   */
  public destroy(): void {
    this._themeHost?.dispose();
  }
}
