/**
 * ChartRenderer Component
 * Dynamically renders the appropriate chart component based on visual type
 * Central switching logic for the Visual Host PCF control
 */

import * as React from 'react';
import { makeStyles, tokens, Text } from '@fluentui/react-components';
import type { IChartDefinition, IAggregatedDataPoint, DrillInteraction, VisualType, IChartData } from '../types';
import { VisualType as VT } from '../types';
import {
  VisualMetricCard,
  MetricCardMatrix,
  type MatrixJustification,
  BarChart,
  LineChart,
  DonutChart,
  StatusDistributionBar,
  MiniTable,
  type IMiniTableItem,
  type IMiniTableColumn,
  GaugeVisual,
  HorizontalStackedBar,
  ChartThemeBridge,
  resolveCardConfig,
} from '@spaarke/visuals';
import { CalendarVisual, type ICalendarEvent } from './CalendarVisual';
import { DueDateCardVisual } from './DueDateCard';
import { DueDateCardListVisual } from './DueDateCardList';
import type { IConfigWebApi } from '../services/ConfigurationLoader';

export interface IChartRendererProps {
  /** Chart definition from Dataverse */
  chartDefinition: IChartDefinition;
  /** Aggregated data for chart rendering */
  chartData?: IChartData;
  /** Callback when user interacts with chart for drill-through */
  onDrillInteraction?: (interaction: DrillInteraction) => void;
  /** Height override for the chart */
  height?: number;
  /** WebAPI for data fetching (needed by DueDateCard visuals) */
  webApi?: IConfigWebApi;
  /** Current record ID for context filtering */
  contextRecordId?: string;
  /** Callback for configured click actions */
  onClickAction?: (recordId: string, entityName?: string, recordData?: Record<string, unknown>) => void;
  /** Callback for "View List" navigation */
  onViewListClick?: () => void;
  /** FetchXML override from PCF property (highest query priority) */
  fetchXmlOverride?: string;
  /** Value format override from PCF property (per-placement) */
  valueFormatOverride?: string;
  /** Width of the container in pixels (for MetricCard matrix sizing) */
  width?: number;
  /** Content justification: left, center, right */
  justification?: MatrixJustification;
  /** Number of cards per row in MetricCard matrix layout */
  columns?: number;
  /** PCF override: show chart definition name as title (v1.2.44) */
  showTitle?: boolean;
  /** PCF override: base title font size (v1.2.44) */
  titleFontSize?: string;
  /**
   * v1.4.3 — Set by VisualHostRoot when the host (CardChrome OR the legacy
   * toolbar row above the chart) is rendering the chart name itself. When
   * true, each chart visual MUST suppress its internal title so the title
   * isn't double-rendered. Defaults to false (legacy behavior).
   */
  hostRenderedTitle?: boolean;
}

const useStyles = makeStyles({
  container: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    width: '100%',
    minWidth: 0, // Allow shrinking in narrow form columns
  },
  placeholder: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    gap: tokens.spacingVerticalM,
    color: tokens.colorNeutralForeground3,
    textAlign: 'center',
    padding: tokens.spacingVerticalL,
  },
  unknownType: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    padding: tokens.spacingVerticalL,
    gap: tokens.spacingVerticalS,
    color: tokens.colorNeutralForeground3,
  },
});

/**
 * Parse configuration JSON from chart definition
 * Returns empty object if parsing fails or input is empty
 */
const parseConfig = (jsonString?: string): Record<string, unknown> => {
  if (!jsonString) return {};
  try {
    return JSON.parse(jsonString) as Record<string, unknown>;
  } catch {
    return {};
  }
};

/**
 * Get visual type name for display
 */
const getVisualTypeName = (visualType: VisualType): string => {
  switch (visualType) {
    case VT.MetricCard:
      return 'Metric Card';
    case VT.BarChart:
      return 'Bar Chart';
    case VT.LineChart:
      return 'Line Chart';
    case VT.AreaChart:
      return 'Area Chart';
    case VT.DonutChart:
      return 'Donut Chart';
    case VT.StatusBar:
      return 'Status Distribution Bar';
    case VT.Calendar:
      return 'Calendar';
    case VT.MiniTable:
      return 'Mini Table';
    case VT.DueDateCard:
      return 'Due Date Card';
    case VT.DueDateCardList:
      return 'Due Date Card List';
    case VT.ReportCardMetric:
      return 'Metric Card (Grade Preset)';
    case VT.Gauge:
      return 'Gauge';
    case VT.HorizontalStackedBar:
      return 'Horizontal Stacked Bar';
    default:
      return `Unknown (${visualType})`;
  }
};

/**
 * ChartRenderer content - Renders the appropriate chart based on visual type.
 * Always rendered inside `ChartThemeBridge` (see `ChartRenderer` below).
 */
const ChartRendererContent: React.FC<IChartRendererProps> = ({
  chartDefinition,
  chartData,
  onDrillInteraction,
  height,
  webApi,
  contextRecordId,
  onClickAction,
  onViewListClick,
  fetchXmlOverride,
  valueFormatOverride,
  width,
  justification,
  columns,
  showTitle: showTitlePcf,
  titleFontSize: titleFontSizePcf,
  hostRenderedTitle = false,
}) => {
  const styles = useStyles();
  const { sprk_visualtype, sprk_name, sprk_configurationjson, sprk_groupbyfield } = chartDefinition;

  // Parse configuration options
  const config = parseConfig(sprk_configurationjson);

  // No data available
  if (!chartData || !chartData.dataPoints || chartData.dataPoints.length === 0) {
    // Some chart types don't need data (MetricCard, DueDateCard types fetch their own)
    if (
      sprk_visualtype !== VT.MetricCard &&
      sprk_visualtype !== VT.ReportCardMetric &&
      sprk_visualtype !== VT.DueDateCard &&
      sprk_visualtype !== VT.DueDateCardList &&
      sprk_visualtype !== VT.Gauge &&
      sprk_visualtype !== VT.HorizontalStackedBar
    ) {
      return (
        <div className={styles.placeholder}>
          <Text size={400}>No data available</Text>
        </div>
      );
    }
  }

  const dataPoints = chartData?.dataPoints || [];
  const drillField = sprk_groupbyfield || '';

  switch (sprk_visualtype) {
    case VT.MetricCard:
    case VT.ReportCardMetric: {
      // Unified MetricCard path — resolveCardConfig auto-applies
      // grade defaults when sprk_visualtype is ReportCardMetric
      const cardConfig = resolveCardConfig(chartDefinition, {
        valueFormatOverride: valueFormatOverride || undefined,
        columns,
        showTitle: showTitlePcf ?? undefined,
        titleFontSize: titleFontSizePcf || undefined,
      });

      // Matrix mode: multiple data points → card grid (groupBy aggregation or field pivot)
      if (dataPoints.length > 1) {
        return (
          <MetricCardMatrix
            title={cardConfig.showTitle ? sprk_name : undefined}
            dataPoints={dataPoints}
            columns={columns}
            width={width}
            height={height}
            justification={justification}
            onDrillInteraction={onDrillInteraction}
            drillField={drillField}
            cardConfig={cardConfig}
          />
        );
      }

      // Single card mode: show first data point or total
      const metricValue = dataPoints.length > 0 ? dataPoints[0].value : chartData?.totalRecords || 0;
      const metricLabel = dataPoints.length > 0 ? dataPoints[0].label : sprk_name;

      return (
        <VisualMetricCard
          value={metricValue}
          label={metricLabel}
          description={chartDefinition.sprk_description}
          trend={config.trend as 'up' | 'down' | 'neutral' | undefined}
          trendValue={config.trendValue as number | undefined}
          onDrillInteraction={onDrillInteraction}
          drillField={drillField}
          drillValue={dataPoints.length > 0 ? dataPoints[0].fieldValue : null}
          interactive={!!onDrillInteraction}
          compact={cardConfig.compact}
          fillContainer
          justification={justification}
          explicitWidth={width}
          explicitHeight={height}
          valueFormat={cardConfig.valueFormat}
          nullDisplay={cardConfig.nullDisplay}
          badge={cardConfig.badge}
          descriptionColor={cardConfig.descriptionColor}
        />
      );
    }

    case VT.BarChart: {
      return (
        <BarChart
          data={dataPoints}
          title={config.showTitle !== false ? sprk_name : undefined}
          orientation={config.orientation as 'vertical' | 'horizontal' | undefined}
          showLabels={config.showLabels as boolean | undefined}
          showLegend={config.showLegend as boolean | undefined}
          onDrillInteraction={onDrillInteraction}
          drillField={drillField}
          height={height ?? 300}
          responsive
        />
      );
    }

    case VT.LineChart:
    case VT.AreaChart: {
      return (
        <LineChart
          data={dataPoints}
          title={config.showTitle !== false ? sprk_name : undefined}
          variant={sprk_visualtype === VT.AreaChart ? 'area' : 'line'}
          showLegend={config.showLegend as boolean | undefined}
          onDrillInteraction={onDrillInteraction}
          drillField={drillField}
          height={height ?? 300}
          lineColor={config.lineColor as string | undefined}
        />
      );
    }

    case VT.DonutChart: {
      // FR-VH-01 / task 020: resolve cardConfig so DonutChart can consume the
      // generic Custom Options (donutLayout, donutCenterMode, colorThresholds,
      // valueFormat, showBreakdownRows, breakdownValueFormat) and the existing
      // fieldPivot data path (VisualHostRoot already routes pivot data into
      // `chartData.dataPoints` for ANY visual type — see VisualHostRoot.tsx:230).
      //
      // Backward compat (NFR-05): when none of the new keys are set in the
      // chart definition's sprk_optionsjson, resolveCardConfig returns
      // undefined/default values, and DonutChart's `cardConfig` branch is
      // inert — the standard rendering path is byte-identical to today.
      const cardConfig = resolveCardConfig(chartDefinition, {
        valueFormatOverride: valueFormatOverride || undefined,
        showTitle: showTitlePcf ?? undefined,
        titleFontSize: titleFontSizePcf || undefined,
      });

      // v1.4.3 — When the host renders the title itself (CardChrome OR the
      // legacy toolbar row above the chart), suppress DonutChart's internal
      // centered title to avoid double-rendering. Falls back to the legacy
      // inline title only when no host slot is available.
      return (
        <DonutChart
          data={dataPoints}
          title={hostRenderedTitle ? undefined : config.showTitle !== false ? sprk_name : undefined}
          innerRadius={config.innerRadius as number | undefined}
          showCenterValue={config.showCenterValue as boolean | undefined}
          centerLabel={config.centerLabel as string | undefined}
          showLegend={config.showLegend as boolean | undefined}
          onDrillInteraction={onDrillInteraction}
          drillField={drillField}
          height={height ?? 300}
          cardConfig={cardConfig}
        />
      );
    }

    case VT.StatusBar: {
      // StatusDistributionBar expects data with label, value, color
      const statusSegments = dataPoints.map(dp => ({
        label: dp.label,
        value: dp.value,
        color: dp.color,
        fieldValue: dp.fieldValue,
      }));

      return (
        <StatusDistributionBar
          segments={statusSegments}
          title={config.showTitle !== false ? sprk_name : undefined}
          showLabels={config.showLabels as boolean | undefined}
          showCounts={config.showCounts as boolean | undefined}
          onDrillInteraction={onDrillInteraction}
          drillField={drillField}
          height={config.barHeight as number | undefined}
        />
      );
    }

    case VT.Calendar: {
      // Calendar expects events with date, count, and optional label/fieldValue
      // Transform dataPoints to calendar events
      const events: ICalendarEvent[] = dataPoints.map(dp => ({
        date:
          dp.fieldValue instanceof Date
            ? dp.fieldValue
            : typeof dp.fieldValue === 'string'
              ? new Date(dp.fieldValue)
              : new Date(),
        count: dp.value,
        label: dp.label,
        fieldValue: dp.fieldValue,
      }));

      // v1.4.24 — title now honors the PCF `showTitle` prop AND hostRenderedTitle
      // (previously only respected `optionsjson.showTitle`, causing two titles
      // to render when CardChrome was showing its own).
      const calendarShowTitle = showTitlePcf !== undefined ? showTitlePcf : config.showTitle !== false;

      return (
        <CalendarVisual
          events={events}
          title={hostRenderedTitle || !calendarShowTitle ? undefined : sprk_name}
          onDrillInteraction={onDrillInteraction}
          drillField={drillField}
          showNavigation={config.showNavigation !== false}
          chartDefinition={chartDefinition}
          webApi={webApi}
          contextRecordId={contextRecordId}
        />
      );
    }

    case VT.MiniTable: {
      // MiniTable expects items with values: Record<string, string | number>
      // Transform dataPoints to table items
      const tableItems: IMiniTableItem[] = dataPoints.map((dp, index) => ({
        id: `row-${index}`,
        values: {
          label: dp.label,
          value: dp.value,
        },
        fieldValue: dp.fieldValue,
      }));

      const tableColumns: IMiniTableColumn[] = [
        { key: 'label', header: 'Name', width: '60%' },
        { key: 'value', header: 'Value', width: '40%', isValue: true },
      ];

      // If config has custom columns, use those
      const customColumns = config.columns as IMiniTableColumn[] | undefined;

      return (
        <MiniTable
          items={tableItems}
          columns={customColumns || tableColumns}
          title={config.showTitle !== false ? sprk_name : undefined}
          onDrillInteraction={onDrillInteraction}
          drillField={drillField}
          topN={config.topN as number | undefined}
          showRank={config.showRank !== false}
        />
      );
    }

    case VT.DueDateCard: {
      if (!webApi) {
        return (
          <div className={styles.placeholder}>
            <Text size={200}>DueDateCard requires WebAPI context</Text>
          </div>
        );
      }
      return (
        <DueDateCardVisual
          chartDefinition={chartDefinition}
          webApi={webApi}
          contextRecordId={contextRecordId}
          onClickAction={onClickAction}
        />
      );
    }

    case VT.DueDateCardList: {
      if (!webApi) {
        return (
          <div className={styles.placeholder}>
            <Text size={200}>DueDateCardList requires WebAPI context</Text>
          </div>
        );
      }
      return (
        <DueDateCardListVisual
          chartDefinition={chartDefinition}
          webApi={webApi}
          contextRecordId={contextRecordId}
          onClickAction={onClickAction}
          onViewListClick={onViewListClick}
          fetchXmlOverride={fetchXmlOverride}
        />
      );
    }

    case VT.Gauge: {
      const cardConfig = resolveCardConfig(chartDefinition, {
        valueFormatOverride: valueFormatOverride || undefined,
        columns,
        showTitle: showTitlePcf ?? undefined,
        titleFontSize: titleFontSizePcf || undefined,
      });
      return (
        <GaugeVisual
          title={cardConfig.showTitle ? sprk_name : undefined}
          dataPoints={dataPoints}
          cardConfig={cardConfig}
          columns={columns}
          width={width}
          height={height}
        />
      );
    }

    case VT.HorizontalStackedBar: {
      const cardConfig = resolveCardConfig(chartDefinition, {
        valueFormatOverride: valueFormatOverride || undefined,
        showTitle: showTitlePcf ?? undefined,
        titleFontSize: titleFontSizePcf || undefined,
      });
      return (
        <HorizontalStackedBar
          title={cardConfig.showTitle ? sprk_name : undefined}
          dataPoints={dataPoints}
          cardConfig={cardConfig}
          height={height}
        />
      );
    }

    default: {
      return (
        <div className={styles.unknownType}>
          <Text size={400} weight="semibold">
            Configuration Error
          </Text>
          <Text size={200}>The configured visual type is not recognized. Please check the chart definition.</Text>
        </div>
      );
    }
  }
};

/**
 * ChartRenderer - Renders the appropriate chart based on visual type.
 *
 * ISS-066: BarChart / LineChart / AreaChart / DonutChart wrap
 * `@fluentui/react-charting`, which is styled through Fluent v8 and never sees
 * the v9 `FluentProvider`, so a dark or high-contrast app left the axis text,
 * gridlines and tooltip light. Every visual renders inside `ChartThemeBridge`
 * (the one chart-rendering entry point of this host), which maps the v8 theme
 * to v9 token CSS variables; it adds no DOM and is inert for non-chart visuals.
 */
export const ChartRenderer: React.FC<IChartRendererProps> = props => (
  <ChartThemeBridge>
    <ChartRendererContent {...props} />
  </ChartThemeBridge>
);
