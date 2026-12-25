/**
 * The filter pane of the rules browser (task 606): search, jurisdiction, IP type, stage, rule family and rule type.
 *
 * Every dropdown lists the release's facet values with their counts (facets cover the whole release, so a choice never hides the
 * others). The stage filter shows only when the response carried a stage facet (task 606b): against a server without it the page has no
 * stage control at all, not a broken one.
 */

import * as React from 'react';
import { Button, Field, Input, Select, makeStyles, tokens } from '@fluentui/react-components';
import { Search20Regular } from '@fluentui/react-icons';
import { ipTypeLabel, jurisdictionLabel, ruleTypeLabel, stageLabel } from '../services/model';
import type { Facet, RuleFacets, RuleFilters } from '../services/rulesBrowserApi';

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
    padding: tokens.spacingHorizontalM,
    minWidth: 0,
    overflowY: 'auto',
    backgroundColor: tokens.colorNeutralBackground2,
    borderRight: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
  },
});

export interface FilterPanelProps {
  facets: RuleFacets | null;
  filters: RuleFilters;
  /** What the person has typed in the search box (the list searches after a pause). */
  searchText: string;
  onSearchText: (value: string) => void;
  onFilter: (next: RuleFilters) => void;
  onClear: () => void;
}

interface FacetSelectProps {
  label: string;
  testId: string;
  facets: readonly Facet[];
  value: string | undefined;
  describe: (value: string) => string;
  onChange: (value: string) => void;
}

const FacetSelect: React.FC<FacetSelectProps> = ({ label, testId, facets, value, describe, onChange }) => (
  <Field label={label}>
    <Select appearance="filled-darker" data-testid={testId} value={value ?? ''} onChange={(_e, data) => onChange(data.value)}>
      <option value="">All</option>
      {facets.map(f => (
        <option key={f.value} value={f.value}>
          {`${describe(f.value)} (${f.count.toLocaleString('en-US')})`}
        </option>
      ))}
    </Select>
  </Field>
);

export const FilterPanel: React.FC<FilterPanelProps> = ({ facets, filters, searchText, onSearchText, onFilter, onClear }) => {
  const s = useStyles();
  const set = (name: keyof RuleFilters) => (value: string) => onFilter({ ...filters, [name]: value === '' ? undefined : value });
  const anySet = searchText.trim() !== '' || Object.values(filters).some(v => v !== undefined && v !== '');
  const stages = facets?.stages;

  return (
    <nav className={s.root} aria-label="Rule filters" data-testid="rulesbrowser-filters">
      <Field label="Search">
        <Input
          appearance="filled-darker"
          data-testid="rulesbrowser-search"
          value={searchText}
          placeholder="Rule key or title"
          contentBefore={<Search20Regular />}
          onChange={(_e, data) => onSearchText(data.value)}
        />
      </Field>
      <FacetSelect
        label="Jurisdiction"
        testId="rulesbrowser-filter-jurisdiction"
        facets={facets?.jurisdictions ?? []}
        value={filters.jurisdiction}
        describe={jurisdictionLabel}
        onChange={set('jurisdiction')}
      />
      <FacetSelect
        label="IP type"
        testId="rulesbrowser-filter-iptype"
        facets={facets?.ipTypes ?? []}
        value={filters.ipType}
        describe={ipTypeLabel}
        onChange={set('ipType')}
      />
      {stages && stages.length > 0 && (
        <FacetSelect
          label="Stage"
          testId="rulesbrowser-filter-stage"
          facets={stages}
          value={filters.stage}
          describe={stageLabel}
          onChange={set('stage')}
        />
      )}
      <FacetSelect
        label="Rule family"
        testId="rulesbrowser-filter-family"
        facets={facets?.triggers ?? []}
        value={filters.trigger}
        describe={v => v}
        onChange={set('trigger')}
      />
      <FacetSelect
        label="Rule type"
        testId="rulesbrowser-filter-ruletype"
        facets={facets?.ruleTypes ?? []}
        value={filters.ruleType}
        describe={ruleTypeLabel}
        onChange={set('ruleType')}
      />
      {anySet && (
        <Button appearance="subtle" data-testid="rulesbrowser-clear" onClick={onClear}>
          Clear filters
        </Button>
      )}
    </nav>
  );
};
