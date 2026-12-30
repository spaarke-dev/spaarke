/**
 * RecordSectionView — the read-only field grid of the RecordSection control
 * (ebilling-r1 task 200).
 *
 * Composition only, from shared `@spaarke/ui-components` pieces:
 *   values        → `useRecordFieldValues` (one read; re-read by re-keying)
 *   labels/types  → `XrmDataverseClient.retrieveEntityMetadata` (page cache)
 *   toolbar       → `useRecordHeaderToolbarActions` (+ AI summary, Refresh)
 *   card + grid   → `RecordHeaderShell` + `FieldGrid`
 *   cells         → `SectionFieldCell` (shared renderers, read-only)
 *
 * Nothing here writes: no form-buffer staging, no `setValue`, no save.
 *
 * Import discipline: every shared import is a deep `dist/*` path (the barrel
 * drags in heavy dependencies), and no `@fluentui/react-icons` import lives in
 * this PCF layer (the Refresh icon comes from the shared record-action map).
 */

import * as React from 'react';
import { Spinner, makeStyles, tokens } from '@fluentui/react-components';
import { FieldGrid, RecordHeaderShell } from '@spaarke/ui-components/dist/components/RecordHeader';
import type { IHeaderToolbarProps, IHeaderToolbarSlot } from '@spaarke/ui-components/dist/components/HeaderToolbar';
import { RECORD_ACTION_ICONS } from '@spaarke/ui-components/dist/components/RecordCommandBar/recordActionIcons';
import { useRecordFieldValues } from '@spaarke/ui-components/dist/hooks/useRecordFieldValues';
import { useRecordHeaderToolbarActions } from '@spaarke/ui-components/dist/hooks/useRecordHeaderToolbarActions';
import {
  RECORDSUMMARY_FIELD,
  RECORD_SUMMARY_EMPTY_TEXT,
} from '@spaarke/ui-components/dist/hooks/toolbarLaunchDefaults';
import { parseRecordSummary } from '@spaarke/ui-components/dist/utils/recordSummary';
import { XrmDataverseClient } from '@spaarke/ui-components/dist/services/XrmDataverseClient';
import type { EntityMetadata } from '@spaarke/ui-components/dist/services/IDataverseClient';
import { CONTROL_VERSION } from './version';
import {
  SECTION_NOT_CONFIGURED_TEXT,
  buildSectionSelect,
  parseRecordSectionConfiguration,
  resolveRecordSection,
} from './recordSectionConfig';
import type { ResolvedSection } from './recordSectionConfig';
import { SectionFieldCell } from './SectionFieldCell';
import { REFRESH_DIRTY_TOOLTIP, REFRESH_TOOLTIP } from './sectionOptions';
import type { ISectionCollapse, ISectionRefresh } from './useRecordSection';

const RefreshIcon = RECORD_ACTION_ICONS.refresh;

/** Per-instance id for the collapsible body (no `useId` on React 16). */
let sectionBodySeq = 0;

const useStyles = makeStyles({
  root: { position: 'relative', width: '100%' },
  // In normal flow, under the body, so it can never sit over the toolbar.
  versionFooter: {
    display: 'block',
    textAlign: 'right',
    paddingRight: tokens.spacingHorizontalXS,
    fontSize: tokens.fontSizeBase100,
    color: tokens.colorNeutralForeground4,
    pointerEvents: 'none',
    userSelect: 'none',
  },
  loadFailed: {
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase300,
    lineHeight: tokens.lineHeightBase300,
  },
  notConfigured: {
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase300,
    lineHeight: tokens.lineHeightBase300,
  },
  // Refresh failure text. Outside the shell body so it shows when collapsed.
  refreshMessage: {
    color: tokens.colorStatusDangerForeground1,
    fontSize: tokens.fontSizeBase200,
    lineHeight: tokens.lineHeightBase200,
    paddingTop: tokens.spacingVerticalXXS,
  },
});

export interface IRecordSectionViewProps {
  entityName: string;
  /** Record GUID without braces; `''` on a create form. */
  recordId: string;
  /** Manifest title. Outranks the layout title. */
  title?: string;
  /** RAW `layoutJson` manifest value. */
  layoutJson: string | null;
  /** Collapse state when `collapsible` is set; `null` = no collapse button. */
  collapse?: ISectionCollapse | null;
  /** Refresh state when `refreshApiPath` is set; `null` = no Refresh slot. */
  refresh?: ISectionRefresh | null;
  showAiSummary?: boolean;
  showTodos?: boolean;
  showNotepad?: boolean;
  /**
   * Reload counter from the host. Each change after mount re-reads the values
   * in place (`refresh({ silent: true })`): no remount, no skeleton, focus kept.
   */
  reloadNonce?: number;
}

/** Plain text shown instead of the fields when the record values cannot be read. */
export const SECTION_LOAD_FAILED_TEXT = 'The figures could not be loaded.';

/**
 * Add the Refresh slot and the collapse prop to the toolbar props. With
 * neither, the input object is returned untouched.
 */
export function composeSectionToolbar(
  base: IHeaderToolbarProps,
  refresh: ISectionRefresh | null | undefined,
  collapse: ISectionCollapse | null | undefined,
  bodyId: string
): IHeaderToolbarProps {
  if (!refresh && !collapse) return base;
  const refreshSlot: IHeaderToolbarSlot | null = refresh
    ? {
        key: 'refresh',
        icon: refresh.busy ? <Spinner size="tiny" aria-label="Refreshing" /> : <RefreshIcon />,
        // Busy or dirty: unavailable but still focusable, so focus is not lost
        // while a refresh runs; the click is ignored in that state.
        onClick: () => {
          if (!refresh.busy && !refresh.dirty) refresh.refresh();
        },
        tooltip: refresh.dirty ? REFRESH_DIRTY_TOOLTIP : REFRESH_TOOLTIP,
        disabledFocusable: refresh.busy || refresh.dirty,
      }
    : null;
  return {
    ...base,
    iconSlots: refreshSlot ? [...base.iconSlots, refreshSlot] : base.iconSlots,
    ...(collapse
      ? { collapse: { collapsed: collapse.collapsed, onToggle: collapse.onToggle, controlsId: bodyId } }
      : {}),
  };
}

/** Entity metadata for the named attributes. `null` while loading or on failure. */
function useSectionMetadata(
  entityName: string,
  attributeNames: readonly string[]
): { metadata: EntityMetadata | null; loading: boolean } {
  const [state, setState] = React.useState<{ metadata: EntityMetadata | null; loading: boolean }>({
    metadata: null,
    loading: !!entityName,
  });
  const namesKey = attributeNames.join(',');

  React.useEffect(() => {
    if (!entityName) {
      setState({ metadata: null, loading: false });
      return undefined;
    }
    let cancelled = false;
    setState(previous => (previous.loading ? previous : { metadata: previous.metadata, loading: true }));
    const names = namesKey.length > 0 ? namesKey.split(',') : undefined;
    void (async (): Promise<void> => {
      let metadata: EntityMetadata | null = null;
      try {
        metadata = await new XrmDataverseClient().retrieveEntityMetadata(entityName, names);
      } catch (err) {
        // Labels fall back to the logical name and renderers to the layout.
        console.warn('[RecordSection] entity metadata could not be read', err);
      }
      if (!cancelled) setState({ metadata, loading: false });
    })();
    return () => {
      cancelled = true;
    };
  }, [entityName, namesKey]);

  return state;
}

export const RecordSectionView: React.FC<IRecordSectionViewProps> = ({
  entityName,
  recordId,
  title,
  layoutJson,
  collapse,
  refresh,
  showAiSummary = true,
  showTodos = true,
  showNotepad = true,
  reloadNonce = 0,
}) => {
  const styles = useStyles();
  const bodyIdRef = React.useRef<string>('');
  if (!bodyIdRef.current) bodyIdRef.current = `record-section-body-${++sectionBodySeq}`;

  // ── 1. Layout ────────────────────────────────────────────────────────────
  const parsed = React.useMemo(() => parseRecordSectionConfiguration(layoutJson), [layoutJson]);
  React.useEffect(() => {
    if (!parsed.ok) console.error('[RecordSection] layoutJson is not valid:', parsed.errors);
  }, [parsed]);

  // ── 2. Metadata (labels, renderers, lookup targets, summary existence) ─────
  const metadataNames = React.useMemo(
    () => (parsed.ok ? [...parsed.config.fields.map(f => f.name), RECORDSUMMARY_FIELD] : [RECORDSUMMARY_FIELD]),
    [parsed]
  );
  const { metadata, loading: metadataLoading } = useSectionMetadata(entityName, metadataNames);

  const resolved: ResolvedSection | null = React.useMemo(
    () => (parsed.ok && !metadataLoading ? resolveRecordSection(parsed.config, metadata) : null),
    [parsed, metadataLoading, metadata]
  );
  React.useEffect(() => {
    if (resolved && resolved.warnings.length > 0) console.warn('[RecordSection] layoutJson:', resolved.warnings);
  }, [resolved]);

  // The sparkle exists only when the table has the summary column; a `$select`
  // naming a missing column would fail the whole read.
  const hasSummaryField = !!metadata?.attributes?.[RECORDSUMMARY_FIELD];

  // ── 3. Values (read-only; withheld until the field list is known) ──────────
  const select = React.useMemo(
    () => (resolved ? buildSectionSelect(resolved.fields, hasSummaryField ? RECORDSUMMARY_FIELD : null) : []),
    [resolved, hasSummaryField]
  );
  const valuesApi = useRecordFieldValues(entityName, resolved && recordId ? recordId : null, select);
  // Re-read in place when the host asks (a successful Refresh).
  const seenNonceRef = React.useRef(reloadNonce);
  const refreshValuesRef = React.useRef(valuesApi.refresh);
  refreshValuesRef.current = valuesApi.refresh;
  React.useEffect(() => {
    if (reloadNonce === seenNonceRef.current) return;
    seenNonceRef.current = reloadNonce;
    void refreshValuesRef.current({ silent: true });
  }, [reloadNonce]);
  // A later successful (silent) re-read sets values but leaves the hook error
  // set, so values win: the failure line shows only while nothing was read.
  const loadFailed = !!valuesApi.error && !valuesApi.loading && !valuesApi.values;
  React.useEffect(() => {
    if (valuesApi.error) console.warn('[RecordSection] record values could not be read', valuesApi.error);
  }, [valuesApi.error]);

  // ── 4. Toolbar ───────────────────────────────────────────────────────────
  const manifestTitle = title && title.trim().length > 0 ? title.trim() : undefined;
  const layoutTitle = parsed.ok && typeof parsed.config.title === 'string' ? parsed.config.title.trim() : '';
  const toolbarTitle = manifestTitle ?? layoutTitle;
  const { toolbarProps } = useRecordHeaderToolbarActions({
    entity: entityName,
    recordId,
    title: toolbarTitle,
    enabled: { checkmark: showTodos, annotation: showNotepad },
  });

  const summaryValue = (valuesApi.values?.[RECORDSUMMARY_FIELD] ?? null) as string | null;
  const fetchSummary = React.useCallback(
    async (): Promise<{ summary: string | null; tldr: string | null; generatedAt: string | null }> =>
      parseRecordSummary(summaryValue),
    [summaryValue]
  );
  // Omit the prop when the column is absent or the maker hid it: that renders
  // no sparkle at all (an always-empty popover would be a dead control).
  const toolbarWithSummary =
    hasSummaryField && showAiSummary
      ? { ...toolbarProps, aiSummary: { onFetchSummary: fetchSummary, emptyText: RECORD_SUMMARY_EMPTY_TEXT } }
      : toolbarProps;
  const toolbar = composeSectionToolbar(toolbarWithSummary, refresh, collapse, bodyIdRef.current);

  const columns = resolved?.columns ?? 3;

  return (
    <div className={styles.root}>
      <RecordHeaderShell
        toolbar={toolbar}
        loading={parsed.ok && (metadataLoading || valuesApi.loading)}
        columns={columns}
        borderless
      >
        {parsed.ok && loadFailed ? (
          <div className={styles.loadFailed} data-testid="record-section-load-failed">
            {SECTION_LOAD_FAILED_TEXT}
          </div>
        ) : parsed.ok ? (
          <FieldGrid columns={columns}>
            {(resolved?.fields ?? []).map((field, index) => (
              <SectionFieldCell
                key={`${index}:${field.name}`}
                field={field}
                values={valuesApi.values}
                attribute={metadata?.attributes?.[field.name]}
              />
            ))}
          </FieldGrid>
        ) : (
          <div className={styles.notConfigured} data-testid="record-section-not-configured">
            {SECTION_NOT_CONFIGURED_TEXT}
          </div>
        )}
      </RecordHeaderShell>
      {refresh?.message ? (
        <div className={styles.refreshMessage} role="alert" data-testid="record-section-refresh-message">
          {refresh.message}
        </div>
      ) : null}
      {collapse?.collapsed ? null : (
        <span className={styles.versionFooter} aria-hidden="true" data-testid="record-section-version">
          v{CONTROL_VERSION}
        </span>
      )}
    </div>
  );
};
