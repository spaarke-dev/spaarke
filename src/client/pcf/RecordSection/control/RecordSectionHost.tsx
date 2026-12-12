/**
 * RecordSectionHost — top-level React wrapper of the RecordSection PCF.
 *
 * - Wraps the view in a `<FluentProvider>` so Fluent v9 CSS variables reach
 *   portal surfaces (tooltips, popovers) that mount outside the PCF root
 *   (pcf-build-scaffold gotcha 6).
 * - Resolves the theme through the shared `themeStorage` utility, with the OS
 *   high-contrast mode taking precedence.
 * - Owns the collapse and Refresh state. A successful refresh, or a change of the
 *   bound `reloadOnChange` value, bumps a reload counter; the view re-reads its values in place, so nothing remounts and
 *   focus, the toolbar and an open popover are kept.
 */

import * as React from 'react';
import { FluentProvider, teamsHighContrastTheme, type Theme } from '@fluentui/react-components';
import {
  getColorSchemeClassName,
  resolveThemeWithUserPreference,
  setupThemeListener,
} from '@spaarke/ui-components/dist/utils/themeStorage';
import { RecordSectionView } from './RecordSectionView';
import { useReloadOnChange, useSectionCollapse, useSectionRefresh } from './useRecordSection';
import { layoutTitle, nonBlank, parseSubgridNames } from './sectionOptions';

/** The section manifest properties (design note 200 section 3.1). */
export interface IRecordSectionOptions {
  collapsible?: boolean;
  initiallyCollapsed?: boolean;
  sectionKey?: string | null;
  refreshApiPath?: string | null;
  refreshEntityPathMap?: string | null;
  refreshOnSubgrids?: string | null;
  /** Epoch ms of the bound `reloadOnChange` DateAndTime value (see `toReloadStamp`); null or absent = not watched. */
  reloadOnChange?: number | null;
  showAiSummary?: boolean;
  showTodos?: boolean;
  showNotepad?: boolean;
}

export interface IRecordSectionHostProps {
  entityName: string;
  /** Record GUID without braces; `''` on a create form. */
  recordId: string;
  title?: string;
  layoutJson: string | null;
  section?: IRecordSectionOptions;
  /** Signed-in user id (`context.userSettings.userId`), for the collapse key. */
  userId?: string;
  /** PCF WebAPI, used only to resolve the BFF host and sign-in identity on the first Refresh. */
  webApi?: ComponentFramework.WebApi;
  /** PCF context, so the theme resolver can read `fluentDesignLanguage`. */
  context?: unknown;
}

function isHighContrast(): boolean {
  if (typeof window === 'undefined' || !window.matchMedia) return false;
  try {
    if (window.matchMedia('(forced-colors: active)').matches) return true;
    if (window.matchMedia('(-ms-high-contrast: active)').matches) return true;
  } catch {
    // matchMedia unavailable
  }
  return false;
}

function resolveTheme(context?: unknown): Theme {
  if (isHighContrast()) return teamsHighContrastTheme;
  return resolveThemeWithUserPreference(context);
}

export const RecordSectionHost: React.FC<IRecordSectionHostProps> = ({
  entityName,
  recordId,
  title,
  layoutJson,
  section,
  userId,
  webApi,
  context,
}) => {
  const [reloadNonce, setReloadNonce] = React.useState(0);
  const onReloaded = React.useCallback(() => setReloadNonce(n => n + 1), []);

  const instanceKey = nonBlank(section?.sectionKey) ?? nonBlank(title) ?? layoutTitle(layoutJson) ?? 'section';
  const collapse = useSectionCollapse({
    enabled: section?.collapsible === true,
    initiallyCollapsed: section?.initiallyCollapsed === true,
    userId: userId ?? '',
    entityName,
    instanceKey,
  });
  const subgridNames = React.useMemo(() => parseSubgridNames(section?.refreshOnSubgrids), [section?.refreshOnSubgrids]);
  const refresh = useSectionRefresh({
    apiPathTemplate: nonBlank(section?.refreshApiPath),
    entityPathMapJson: section?.refreshEntityPathMap ?? null,
    subgridNames,
    entityName,
    recordId,
    webApi,
    onReloaded,
  });

  // A change of the bound reloadOnChange value (Modified On: every form save) re-reads the values through the same
  // reload counter as a successful Refresh; nothing else fetches.
  useReloadOnChange(section?.reloadOnChange, recordId, onReloaded);

  const [theme, setTheme] = React.useState<Theme>(() => resolveTheme(context));
  React.useEffect(() => {
    const cleanupShared = setupThemeListener(() => setTheme(resolveTheme(context)), context);
    let hcQuery: MediaQueryList | null = null;
    const handleHc = (): void => setTheme(resolveTheme(context));
    try {
      hcQuery = window.matchMedia('(forced-colors: active)');
      hcQuery.addEventListener('change', handleHc);
    } catch {
      // matchMedia unavailable
    }
    return () => {
      cleanupShared();
      if (hcQuery) hcQuery.removeEventListener('change', handleHc);
    };
  }, [context]);

  return (
    <FluentProvider theme={theme} className={getColorSchemeClassName()} style={{ width: '100%' }}>
      {/* Keyed on the record only, so values from the previous record never
          show under the new one. A refresh re-reads in place (reloadNonce). */}
      <RecordSectionView
        key={recordId}
        reloadNonce={reloadNonce}
        entityName={entityName}
        recordId={recordId}
        title={title}
        layoutJson={layoutJson}
        collapse={collapse}
        refresh={refresh}
        showAiSummary={section?.showAiSummary !== false}
        showTodos={section?.showTodos !== false}
        showNotepad={section?.showNotepad !== false}
      />
    </FluentProvider>
  );
};
