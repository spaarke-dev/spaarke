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
 * A right created straight into an ACTIVE stage (neither Planned nor Closed) needs the base date its filing type's creating Action
 * code names (filing date or national-phase entry date; none for `NONE`): the server refuses it otherwise (400
 * `ip_base_date_required`). The step reads the code of the picked filing type and shows that ONE date, required; Planned and
 * `NONE` show none. The server still decides: its refusal reaches the user verbatim.
 *
 * A right on a PCT phase route has the filing date of its PCT application, and a validation or a unitary patent that of its European
 * patent, in every stage: when the chosen parent is one that the person can read, its date is shown and not sent; otherwise the filing
 * date is a field (the international filing date on a phase route), required only where {@link IpInternationalDateNeed} says.
 *
 * Fluent v9 semantic tokens only (ADR-021). No write of any kind here (ADR-002): the step reads, the wizard's onFinish
 * posts to the BFF.
 */
import * as React from 'react';
import {
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  Radio,
  RadioGroup,
  Select,
  Spinner,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';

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
  fetchIpFilingTypeDates,
  fetchIpFilingTypes,
  fetchIpOffices,
  fetchIpStages,
  IP_BASE_DATE_COLUMNS,
  readIpParentFilingDate,
  type IIpFilingTypeDates,
  type IIpFilingTypeOption,
  type IIpOffice,
  type IIpParentOption,
  type IIpStageOption,
  type IpFilingDateSource,
} from './ipRightService';
import {
  NO_INTERNATIONAL_DATE_HINT,
  clearAfterFamilyChange,
  clearAfterFilingTypeChange,
  clearAfterOfficeChange,
  clearAfterTypeChange,
  initialIpRightForm,
  ipBaseDateNeed,
  ipBaseDateProblem,
  ipFormProblem,
  ipInternationalDateNeed,
  ipInternationalDateProblem,
  parentLookupOffice,
  parentStepApplies,
  requiresExistingFamily,
  type IIpLaunchSeed,
  type IIpRightFormState,
  type IpBaseDateNeed,
  type IpFamilyMode,
  type IpInternationalDateNeed,
} from './ipRightRules';
import { IpPctFilingDate } from './IpPctFilingDate';

// ---------------------------------------------------------------------------
// Props
// ---------------------------------------------------------------------------

/** What the step hands the wizard on every change. */
export interface IIpRightStepSnapshot {
  form: IIpRightFormState;
  offices: readonly IIpOffice[];
  filingTypes: readonly IIpFilingTypeOption[];
  /** The base date the form asks for (none in Planned, for a `NONE` code, or while the code is not known). */
  baseDateNeed: IpBaseDateNeed;
  /** Whether the form shows or asks for a filing date that comes from the parent (none when the date is the right's own). */
  internationalDateNeed: IpInternationalDateNeed;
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
  loading: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
    color: tokens.colorNeutralForeground3,
  },
  hint: { color: tokens.colorNeutralForeground3 },
});

// ---------------------------------------------------------------------------
// A list that loads from a key and never shows an answer meant for another key
// ---------------------------------------------------------------------------

interface IListState<T> {
  /** The key `items` were loaded for (`null` = none), so a caller can tell an answer for another key from the current one. */
  forKey: string | null;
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
  const [state, setState] = React.useState<IListState<T>>({
    forKey: null,
    items: NO_ITEMS,
    loading: key !== null,
    error: null,
  });
  const loadRef = React.useRef(load);
  loadRef.current = load;

  React.useEffect(() => {
    if (key === null) {
      setState({ forKey: null, items: NO_ITEMS, loading: false, error: null });
      return undefined;
    }
    let current = true;
    setState({ forKey: key, items: NO_ITEMS, loading: true, error: null });
    loadRef.current().then(
      items => {
        if (current) setState({ forKey: key, items, loading: false, error: null });
      },
      (err: unknown) => {
        if (current) setState({ forKey: key, items: NO_ITEMS, loading: false, error: messageOf(err, what) });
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

  // The base date: asked for only in an active stage, and only the one the filing type's creating Action code names. The row is read
  // in every stage, for the route.
  const stage = stages.items.find(st => st.id === form.stageId);
  const actionCodeKey = filingType ? `ac|${filingType.id}` : null;
  const actionCode = useKeyedList<IIpFilingTypeDates>(
    actionCodeKey,
    async () => [await fetchIpFilingTypeDates(dataService, (filingType as IIpFilingTypeOption).id)],
    'The date this filing type needs could not be read'
  );
  // A render between a key change and its answer must not show the old filing type's code as the new one's.
  const actionCodeLoading = actionCodeKey !== null && (actionCode.loading || actionCode.forKey !== actionCodeKey);
  const actionCodeError = actionCodeKey !== null ? actionCode.error : null;
  const actionCodeValue = actionCode.items[0]?.actionCode ?? null;
  const dateSource = actionCodeLoading ? null : (actionCode.items[0]?.source ?? null);
  // Memoised: the snapshot effect below depends on it, and a new object every render would report a snapshot every render.
  const baseDateNeed = React.useMemo(
    () =>
      ipBaseDateNeed(stage, filingType, {
        loading: actionCodeLoading,
        error: actionCodeError,
        code: actionCodeValue,
        source: dateSource,
      }),
    [stage, filingType, actionCodeLoading, actionCodeError, actionCodeValue, dateSource]
  );

  // A filing date that comes from the parent: the parent's when the chosen parent is the one it comes from, else asked for.
  const parentDateKey = dateSource && askParent && form.parentId ? `${dateSource}|${form.parentId}` : null;
  const parentDate = useKeyedList<string | null>(
    parentDateKey,
    async () => [await readIpParentFilingDate(dataService, form.parentId, dateSource as IpFilingDateSource)],
    'The parent right could not be read'
  );
  const parentDateLoading = parentDateKey !== null && (parentDate.loading || parentDate.forKey !== parentDateKey);
  const recordedDate = parentDateKey !== null && !parentDateLoading ? (parentDate.items[0] ?? null) : null;
  const internationalDateNeed = React.useMemo(
    () =>
      ipInternationalDateNeed(
        filingType,
        { loading: actionCodeLoading, error: actionCodeError, code: actionCodeValue, source: dateSource },
        { loading: parentDateLoading, date: recordedDate },
        stage
      ),
    [
      filingType,
      actionCodeLoading,
      actionCodeError,
      actionCodeValue,
      dateSource,
      parentDateLoading,
      recordedDate,
      stage,
    ]
  );
  const internationalDateProblem = ipInternationalDateProblem(
    form,
    baseDateNeed,
    internationalDateNeed.kind === 'ask' ? internationalDateNeed.source : undefined
  );

  const problem = ipFormProblem(form, filingType, parents.items, stages.items, baseDateNeed, internationalDateNeed);
  const snapshotRef = React.useRef(onSnapshot);
  snapshotRef.current = onSnapshot;
  React.useEffect(() => {
    snapshotRef.current({
      form,
      offices: offices.items,
      filingTypes: filingTypes.items,
      baseDateNeed,
      internationalDateNeed,
      problem,
    });
  }, [form, offices.items, filingTypes.items, baseDateNeed, internationalDateNeed, problem]);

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
  const onFamilyModeChange = React.useCallback((_e: React.SyntheticEvent<HTMLDivElement>, data: { value: string }) => {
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
  const onBaseDateChange = React.useCallback((_e: React.ChangeEvent<HTMLInputElement>, data: { value: string }) => {
    setForm(f => ({ ...f, baseDate: data.value }));
  }, []);
  const onInternationalDateChange = React.useCallback(
    (_e: React.ChangeEvent<HTMLInputElement>, data: { value: string }) => {
      setForm(f => ({ ...f, internationalFilingDate: data.value }));
    },
    []
  );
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

  const anyLoading =
    offices.loading ||
    filingTypes.loading ||
    stages.loading ||
    parents.loading ||
    actionCodeLoading ||
    parentDateLoading;
  const errorBar = (message: string | null) =>
    message ? (
      <MessageBar intent="error" role="alert">
        <MessageBarBody>{message}</MessageBarBody>
      </MessageBar>
    ) : null;

  const baseDateField =
    baseDateNeed.kind === 'needed' ? (
      <Field
        label={baseDateNeed.date.label}
        required
        validationState={form.baseDate && ipBaseDateProblem(form.baseDate, baseDateNeed.date) ? 'error' : undefined}
        validationMessage={
          form.baseDate ? (ipBaseDateProblem(form.baseDate, baseDateNeed.date) ?? undefined) : undefined
        }
      >
        <Input type="date" value={form.baseDate} onChange={onBaseDateChange} />
      </Field>
    ) : null;
  let internationalDateField: React.ReactElement | null = null;
  const sourcedDateLabel = (source: IpFilingDateSource) =>
    IP_BASE_DATE_COLUMNS[source === 'pct' ? 'internationalFiling' : 'filing'].label;
  if (internationalDateNeed.kind === 'fromParent') {
    internationalDateField = (
      <IpPctFilingDate
        label={sourcedDateLabel(internationalDateNeed.source)}
        source={internationalDateNeed.source}
        date={internationalDateNeed.date}
      />
    );
  } else if (internationalDateNeed.kind === 'ask') {
    internationalDateField = (
      <Field
        label={sourcedDateLabel(internationalDateNeed.source)}
        required={internationalDateNeed.required}
        validationState={internationalDateProblem ? 'error' : undefined}
        validationMessage={internationalDateProblem ?? undefined}
        hint={form.internationalFilingDate || internationalDateNeed.required ? undefined : NO_INTERNATIONAL_DATE_HINT}
      >
        <Input type="date" value={form.internationalFilingDate} onChange={onInternationalDateChange} />
      </Field>
    );
  }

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
              <Input
                value={form.name}
                onChange={onNameChange}
                placeholder="Enter the title of the right"
                autoComplete="off"
              />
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
            {baseDateField && internationalDateField ? (
              <div className={styles.row}>
                {baseDateField}
                {internationalDateField}
              </div>
            ) : (
              (baseDateField ?? internationalDateField)
            )}
            {errorBar(actionCodeError)}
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
