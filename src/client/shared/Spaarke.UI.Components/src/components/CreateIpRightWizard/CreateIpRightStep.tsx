/**
 * CreateIpRightStep.tsx — the one form step of the IP create wizard (spaarke-ip-module-r1 task 042; FR-25, FR-28).
 *
 * The steps FR-25 names (type, office, filing type, parent, family) are the SECTIONS of this one step. `CreateRecordWizard`
 * has exactly one entity step, and every dependent list is expressible inside it (each list is a function of the answers above
 * it), so the shell is not forked: nothing here needs a second step. Each section appears only once the answers it depends on
 * are given, which is what a stepper would do:
 *
 *   Type -> Office (offices that hold a filing type of the type) -> Filing type (valid for type + office)
 *        -> Family (new / existing) -> Parent (the family's rights the filing type allows; hidden when the rule is "none")
 *        -> Stage, title, application number -> Matter (optional)
 *
 * Every list is the BFF's (`/api/ip/lookups`, task 028), so a picker never offers what the save would refuse. A lookup that
 * fails leaves its list empty and says why; the form cannot be completed (fail closed), it never falls back to a guess.
 *
 * Fluent v9 semantic tokens only (ADR-021). No write of any kind here (ADR-002): the step reads, the wizard's onFinish
 * posts to the BFF.
 */
import * as React from 'react';
import { Field, Input, MessageBar, MessageBarBody, Radio, RadioGroup, Select, Spinner, Text, makeStyles, tokens } from '@fluentui/react-components';

import { WizardStepHeader } from '../Wizard/WizardStepHeader';
import { DataverseLookupField } from '../LookupField/DataverseLookupField';
import type { ILookupItem } from '../../types/LookupTypes';
import type { IDataService, INavigationService } from '../../types/serviceInterfaces';
import type { ResponseFetchFn } from '../../utils/fetchTypes';
import {
  IP_TYPE_OPTIONS,
  defaultIpStage,
  describeIpParent,
  fetchIpAllowedParents,
  fetchIpFilingTypes,
  fetchIpOffices,
  fetchIpStages,
  type IIpFilingTypeOption,
  type IIpOffice,
  type IIpParentOption,
  type IIpStageOption,
} from './ipRightService';
import {
  clearAfterFamilyChange,
  clearAfterFilingTypeChange,
  clearAfterOfficeChange,
  clearAfterTypeChange,
  initialIpRightForm,
  ipFormProblem,
  parentLookupOffice,
  parentStepApplies,
  requiresExistingFamily,
  type IIpLaunchSeed,
  type IIpRightFormState,
  type IpFamilyMode,
} from './ipRightRules';

// ---------------------------------------------------------------------------
// Props
// ---------------------------------------------------------------------------

/** What the step hands the wizard on every change. */
export interface IIpRightStepSnapshot {
  form: IIpRightFormState;
  offices: readonly IIpOffice[];
  filingTypes: readonly IIpFilingTypeOption[];
  /** `null` when the form can be saved; otherwise why not, in the user's words. */
  problem: string | null;
}

export interface ICreateIpRightStepProps {
  /** `@spaarke/auth`'s fetch (or any fetch with the same shape); a function, never a token (ADR-028). */
  authenticatedFetch: ResponseFetchFn;
  bffBaseUrl: string;
  /** Reads only (the stage list). Never written to. */
  dataService: IDataService;
  /** The Dataverse lookup side pane, for the family and the matter. */
  navigationService?: INavigationService;
  /** Where the form starts: the wizard re-mounts this step on Back, so it passes the form it last saw. */
  initialForm?: IIpRightFormState;
  /** What the launch context says (type, family, parent, matter). Used when there is no `initialForm`. */
  seed?: IIpLaunchSeed;
  onSnapshot: (snapshot: IIpRightStepSnapshot) => void;
}

// ---------------------------------------------------------------------------
// Styles
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  form: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalL },
  section: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM },
  sectionTitle: {
    color: tokens.colorNeutralForeground1,
    borderBottomWidth: '1px',
    borderBottomStyle: 'solid',
    borderBottomColor: tokens.colorNeutralStroke2,
    paddingBottom: tokens.spacingVerticalXS,
  },
  sectionFields: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
    paddingLeft: tokens.spacingHorizontalS,
  },
  row: { display: 'grid', gridTemplateColumns: '1fr 1fr', gap: tokens.spacingHorizontalM },
  loading: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalS, color: tokens.colorNeutralForeground3 },
  hint: { color: tokens.colorNeutralForeground3 },
});

// ---------------------------------------------------------------------------
// A list that loads from a key and never shows an answer meant for another key
// ---------------------------------------------------------------------------

interface IListState<T> {
  items: T[];
  loading: boolean;
  error: string | null;
}

const NO_ITEMS: never[] = [];

function messageOf(err: unknown, what: string): string {
  const detail = err instanceof Error && err.message ? err.message : '';
  return detail ? `${what}: ${detail}` : `${what}.`;
}

/**
 * Loads `load()` whenever `key` changes (`null` = nothing to load: an empty list). An answer for a key that is no longer
 * current is dropped, so a slow answer for the old office never lands on the new one.
 */
function useKeyedList<T>(key: string | null, load: () => Promise<T[]>, what: string): IListState<T> {
  const [state, setState] = React.useState<IListState<T>>({ items: NO_ITEMS, loading: key !== null, error: null });
  const loadRef = React.useRef(load);
  loadRef.current = load;

  React.useEffect(() => {
    if (key === null) {
      setState({ items: NO_ITEMS, loading: false, error: null });
      return undefined;
    }
    let current = true;
    setState({ items: NO_ITEMS, loading: true, error: null });
    loadRef.current().then(
      items => {
        if (current) setState({ items, loading: false, error: null });
      },
      (err: unknown) => {
        if (current) setState({ items: NO_ITEMS, loading: false, error: messageOf(err, what) });
      }
    );
    return () => {
      current = false;
    };
  }, [key, what]);

  return state;
}

// ---------------------------------------------------------------------------
// Component
// ---------------------------------------------------------------------------

export const CreateIpRightStep: React.FC<ICreateIpRightStepProps> = ({
  authenticatedFetch,
  bffBaseUrl,
  dataService,
  navigationService,
  initialForm,
  seed,
  onSnapshot,
}) => {
  const styles = useStyles();
  const [form, setForm] = React.useState<IIpRightFormState>(() => initialForm ?? initialIpRightForm(seed));

  const ipType = form.ipType;
  const offices = useKeyedList<IIpOffice>(
    ipType === null ? null : `office|${ipType}`,
    () => fetchIpOffices(authenticatedFetch, bffBaseUrl, ipType as number),
    'The offices could not be loaded'
  );
  const filingTypes = useKeyedList<IIpFilingTypeOption>(
    ipType === null || !form.officeCode ? null : `ft|${ipType}|${form.officeCode}`,
    () => fetchIpFilingTypes(authenticatedFetch, bffBaseUrl, ipType as number, form.officeCode),
    'The filing types could not be loaded'
  );
  const stages = useKeyedList<IIpStageOption>(
    ipType === null ? null : `stage|${ipType}`,
    () => fetchIpStages(dataService, ipType as number),
    'The stages could not be loaded'
  );

  // The selected filing type is whatever the CURRENT list holds under the chosen code, so a stale code selects nothing.
  const filingType = filingTypes.items.find(f => f.code === form.filingTypeCode);
  const askParent = parentStepApplies(filingType, form);
  const parents = useKeyedList<IIpParentOption>(
    askParent && filingType ? `parent|${filingType.code}|${form.family?.id}|${form.officeCode}` : null,
    () =>
      fetchIpAllowedParents(
        authenticatedFetch,
        bffBaseUrl,
        (filingType as IIpFilingTypeOption).code,
        (form.family as ILookupItem).id,
        parentLookupOffice(filingType as IIpFilingTypeOption, form.officeCode)
      ),
    'The parent rights could not be loaded'
  );

  // A launch that names a parent keeps it only when the BFF lists it for this family and filing type.
  React.useEffect(() => {
    if (form.parentId && !parents.loading && !parents.error && !parents.items.some(p => p.id === form.parentId)) {
      setForm(f => ({ ...f, parentId: '' }));
    }
  }, [form.parentId, parents.items, parents.loading, parents.error]);

  // The stage starts at the first one in order (Draft) and follows the type: a list for another type cannot hold the old one.
  React.useEffect(() => {
    if (stages.loading || stages.error) return;
    if (!stages.items.some(s => s.id === form.stageId)) {
      setForm(f => ({ ...f, stageId: defaultIpStage(stages.items)?.id ?? '' }));
    }
  }, [stages.items, stages.loading, stages.error, form.stageId]);

  const problem = ipFormProblem(form, filingType, parents.items, stages.items);
  const snapshotRef = React.useRef(onSnapshot);
  snapshotRef.current = onSnapshot;
  React.useEffect(() => {
    snapshotRef.current({ form, offices: offices.items, filingTypes: filingTypes.items, problem });
  }, [form, offices.items, filingTypes.items, problem]);

  // -- Handlers -------------------------------------------------------------------------------------------------------

  const onTypeChange = React.useCallback((_e: React.ChangeEvent<HTMLSelectElement>, data: { value: string }) => {
    setForm(f => clearAfterTypeChange(f, data.value === '' ? null : Number(data.value)));
  }, []);
  const onOfficeChange = React.useCallback((_e: React.ChangeEvent<HTMLSelectElement>, data: { value: string }) => {
    setForm(f => clearAfterOfficeChange(f, data.value));
  }, []);
  const onFilingTypeChange = React.useCallback(
    (_e: React.ChangeEvent<HTMLSelectElement>, data: { value: string }) => {
      const chosen = filingTypes.items.find(ft => ft.code === data.value);
      setForm(f => clearAfterFilingTypeChange(f, data.value, chosen));
    },
    [filingTypes.items]
  );
  const onFamilyModeChange = React.useCallback((_e: React.FormEvent<HTMLDivElement>, data: { value: string }) => {
    const mode = data.value as IpFamilyMode;
    setForm(f => clearAfterFamilyChange(f, mode, mode === 'existing' ? f.family : null));
  }, []);
  const onFamilyChange = React.useCallback((item: ILookupItem | null) => {
    setForm(f => clearAfterFamilyChange(f, 'existing', item));
  }, []);
  const onParentChange = React.useCallback((_e: React.ChangeEvent<HTMLSelectElement>, data: { value: string }) => {
    setForm(f => ({ ...f, parentId: data.value }));
  }, []);
  const onStageChange = React.useCallback((_e: React.ChangeEvent<HTMLSelectElement>, data: { value: string }) => {
    setForm(f => ({ ...f, stageId: data.value }));
  }, []);
  const onNameChange = React.useCallback((_e: React.ChangeEvent<HTMLInputElement>, data: { value: string }) => {
    setForm(f => ({ ...f, name: data.value }));
  }, []);
  const onApplicationNumberChange = React.useCallback(
    (_e: React.ChangeEvent<HTMLInputElement>, data: { value: string }) => {
      setForm(f => ({ ...f, applicationNumber: data.value }));
    },
    []
  );
  const onMatterChange = React.useCallback((item: ILookupItem | null) => {
    setForm(f => ({ ...f, matter: item }));
  }, []);

  // The side pane lists only families of the chosen type: a family of another type could not hold this right.
  const familyFilters = React.useMemo(
    () =>
      ipType === null
        ? undefined
        : [
            {
              entityLogicalName: 'sprk_ipfamily',
              filterXml: `<filter><condition attribute="sprk_iptype" operator="eq" value="${ipType}"/></filter>`,
            },
          ],
    [ipType]
  );

  const mustJoinFamily = requiresExistingFamily(filingType);

  // -- Render ---------------------------------------------------------------------------------------------------------

  const anyLoading = offices.loading || filingTypes.loading || stages.loading || parents.loading;
  const errorBar = (message: string | null) =>
    message ? (
      <MessageBar intent="error" role="alert">
        <MessageBarBody>{message}</MessageBarBody>
      </MessageBar>
    ) : null;

  return (
    <div className={styles.form}>
      <div>
        <WizardStepHeader
          title="Create IP Right"
          subtitle="Choose what the right is and where it is filed. Only filing types and parents that the right can take are offered."
        />
      </div>

      {/* Classification */}
      <div className={styles.section}>
        <Text size={400} weight="semibold" className={styles.sectionTitle}>
          Classification
        </Text>
        <div className={styles.sectionFields}>
          <div className={styles.row}>
            <Field label="Type" required>
              <Select value={ipType === null ? '' : String(ipType)} onChange={onTypeChange}>
                <option value="">Choose a type</option>
                {IP_TYPE_OPTIONS.map(t => (
                  <option key={t.value} value={String(t.value)}>
                    {t.label}
                  </option>
                ))}
              </Select>
            </Field>
            {ipType !== null && (
              <Field label="Office" required>
                <Select
                  value={offices.items.some(o => o.code === form.officeCode) ? form.officeCode : ''}
                  onChange={onOfficeChange}
                  disabled={offices.loading}
                >
                  <option value="">{offices.loading ? 'Loading offices…' : 'Choose an office'}</option>
                  {offices.items.map(o => (
                    <option key={o.id} value={o.code}>
                      {o.name ? `${o.code} · ${o.name}` : o.code}
                    </option>
                  ))}
                </Select>
              </Field>
            )}
          </div>
          {errorBar(offices.error)}

          {ipType !== null && form.officeCode && (
            <>
              <Field label="Filing type" required>
                <Select
                  value={filingType ? filingType.code : ''}
                  onChange={onFilingTypeChange}
                  disabled={filingTypes.loading}
                >
                  <option value="">{filingTypes.loading ? 'Loading filing types…' : 'Choose a filing type'}</option>
                  {filingTypes.items.map(ft => (
                    <option key={ft.id} value={ft.code}>
                      {ft.name}
                    </option>
                  ))}
                </Select>
              </Field>
              {errorBar(filingTypes.error)}
              {!filingTypes.loading && !filingTypes.error && filingTypes.items.length === 0 && (
                <Text size={200} className={styles.hint}>
                  No filing type is available for this type at this office.
                </Text>
              )}
            </>
          )}
        </div>
      </div>

      {/* Family and parent */}
      {filingType && (
        <div className={styles.section}>
          <Text size={400} weight="semibold" className={styles.sectionTitle}>
            Family
          </Text>
          <div className={styles.sectionFields}>
            <Field label="Family" required>
              <RadioGroup layout="horizontal" value={form.familyMode} onChange={onFamilyModeChange}>
                <Radio value="new" label="New family" disabled={mustJoinFamily} />
                <Radio value="existing" label="Existing family" />
              </RadioGroup>
            </Field>
            {mustJoinFamily && (
              <Text size={200} className={styles.hint}>
                This filing type needs a parent right, so it is added to an existing family.
              </Text>
            )}
            {form.familyMode === 'existing' && (
              <DataverseLookupField
                label="Family"
                required
                entityType="sprk_ipfamily"
                value={form.family}
                onChange={onFamilyChange}
                navigationService={navigationService}
                filters={familyFilters}
              />
            )}

            {askParent && (
              <>
                <Field
                  label={filingType.parentRule === 'required' ? 'Parent right' : 'Parent right (optional)'}
                  required={filingType.parentRule === 'required'}
                >
                  <Select
                    value={parents.items.some(p => p.id === form.parentId) ? form.parentId : ''}
                    onChange={onParentChange}
                    disabled={parents.loading}
                  >
                    <option value="">
                      {parents.loading
                        ? 'Loading parent rights…'
                        : filingType.parentRule === 'required'
                          ? 'Choose the parent right'
                          : 'No parent'}
                    </option>
                    {parents.items.map(p => (
                      <option key={p.id} value={p.id}>
                        {describeIpParent(p)}
                      </option>
                    ))}
                  </Select>
                </Field>
                {errorBar(parents.error)}
                {!parents.loading && !parents.error && parents.items.length === 0 && (
                  <Text size={200} className={styles.hint}>
                    This family holds no right this filing type can have as a parent.
                  </Text>
                )}
              </>
            )}
          </div>
        </div>
      )}

      {/* Details */}
      {filingType && (
        <div className={styles.section}>
          <Text size={400} weight="semibold" className={styles.sectionTitle}>
            Details
          </Text>
          <div className={styles.sectionFields}>
            <Field label="Title" required>
              <Input value={form.name} onChange={onNameChange} placeholder="Enter the title of the right" autoComplete="off" />
            </Field>
            <div className={styles.row}>
              <Field label="Application number">
                <Input value={form.applicationNumber} onChange={onApplicationNumberChange} autoComplete="off" />
              </Field>
              <Field label="Stage" required>
                <Select
                  value={stages.items.some(s => s.id === form.stageId) ? form.stageId : ''}
                  onChange={onStageChange}
                  disabled={stages.loading}
                >
                  {stages.loading && <option value="">Loading stages…</option>}
                  {stages.items.map(s => (
                    <option key={s.id} value={s.id}>
                      {s.name}
                    </option>
                  ))}
                </Select>
              </Field>
            </div>
            {errorBar(stages.error)}
            <DataverseLookupField
              label="Matter (optional)"
              entityType="sprk_matter"
              value={form.matter}
              onChange={onMatterChange}
              navigationService={navigationService}
            />
          </div>
        </div>
      )}
      {anyLoading && (
        <div className={styles.loading}>
          <Spinner size="tiny" />
          <Text size={200}>Loading…</Text>
        </div>
      )}
    </div>
  );
};

export default CreateIpRightStep;
