/**
 * CreateRecordStep.tsx
 * Step 2 of the "Create New Matter" wizard -- 2-column form with lookup fields.
 *
 * Layout (CSS Grid):
 *   +---------------------------+------------------------------+
 *   |  Matter Type (lookup)     |  Practice Area (lookup)       |
 *   +---------------------------+------------------------------+
 *   |  Matter Name (Input, full-width) *                       |
 *   +---------------------------+------------------------------+
 *   |  Assigned Attorney (lookup)|  Assigned Paralegal (lookup) |
 *   +---------------------------+------------------------------+
 *   |  Summary (Textarea, full-width) + "Generate with AI"     |
 *   +----------------------------------------------------------+
 *
 * Lookup fields use LookupField component with debounced Dataverse search.
 * Summary has an AI generate button that calls BFF endpoint.
 *
 * Form validation:
 *   Required: Matter Type, Practice Area, Matter Name
 *   -> `onValidChange(true)` emitted when all three have values
 *
 * Constraints:
 *   - Fluent v9 only: Input, Textarea, Field, Label, Skeleton, Button, Spinner
 *   - makeStyles with semantic tokens -- ZERO hardcoded colours
 *   - Supports light, dark, and high-contrast modes
 */

import * as React from 'react';
import {
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  Skeleton,
  SkeletonItem,
  Text,
  Badge,
  Textarea,
  Button,
  Spinner,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { SparkleRegular } from '@fluentui/react-icons';
import {
  ICreateRecordStepProps,
  ICreateMatterFormState,
  IAiPrefillState,
  IAiPrefillFields,
  FormAction,
} from './formTypes';
import { AiFieldTag } from './AiFieldTag';
import { DataverseLookupField } from '../LookupField';
import {
  searchMatterTypes,
  searchPracticeAreas,
  searchContactsAsLookup,
  searchOrganizationsAsLookup,
  fetchAiDraftSummary,
  AI_DRAFT_UNAVAILABLE_MESSAGE,
} from './matterService';
import type { ILookupItem } from '../../types/LookupTypes';
import { getSessionAiFields, useAiPrefill, type IResolvedPrefillFields } from '../../hooks/useAiPrefill';
import { cleanGuid } from '../../services/PolymorphicResolverService';

// ---------------------------------------------------------------------------
// Constants
// ---------------------------------------------------------------------------

const PREFILL_PATH = '/api/workspace/matters/pre-fill';

// ---------------------------------------------------------------------------
// Initial state factories
// ---------------------------------------------------------------------------

function buildInitialFormState(): ICreateMatterFormState {
  return {
    matterTypeId: '',
    matterTypeName: '',
    practiceAreaId: '',
    practiceAreaName: '',
    matterName: '',
    assignedAttorneyId: '',
    assignedAttorneyName: '',
    assignedParalegalId: '',
    assignedParalegalName: '',
    assignedOutsideCounselId: '',
    assignedOutsideCounselName: '',
    summary: '',
  };
}

// ---------------------------------------------------------------------------
// Reducer
// ---------------------------------------------------------------------------

interface ICombinedState {
  form: ICreateMatterFormState;
  ai: IAiPrefillState;
}

function combinedReducer(state: ICombinedState, action: FormAction): ICombinedState {
  switch (action.type) {
    case 'SET_FIELD': {
      return {
        ...state,
        form: { ...state.form, [action.field]: action.value },
      };
    }

    case 'SET_LOOKUP': {
      return {
        ...state,
        form: {
          ...state.form,
          [action.idField]: action.id,
          [action.nameField]: action.name,
        },
      };
    }

    case 'APPLY_AI_PREFILL': {
      const fields = action.fields;
      const nextForm = { ...state.form };
      const prefilledFields = new Set<keyof ICreateMatterFormState>();

      (Object.keys(fields) as (keyof IAiPrefillFields)[]).forEach(key => {
        const val = fields[key];
        if (val !== undefined && val !== '') {
          (nextForm as Record<string, string>)[key] = val as string;
          prefilledFields.add(key as keyof ICreateMatterFormState);
          // A lookup name with no matching row arrives without an id: drop the earlier row's id, or the form would show
          // the new name and save the old row.
          const idKey = key.replace(/Name$/, 'Id');
          if (idKey !== key && idKey in nextForm && !(fields as Record<string, string>)[idKey]) {
            (nextForm as Record<string, string>)[idKey] = '';
          }
        }
      });

      return {
        form: nextForm,
        ai: {
          ...state.ai,
          prefilledFields,
        },
      };
    }

    case 'AI_PREFILL_LOADING': {
      return {
        ...state,
        // The marks stay: a run that fails or finds nothing leaves the earlier AI values in the form (#4812).
        ai: { ...state.ai, status: 'loading' },
      };
    }

    case 'AI_PREFILL_SUCCESS': {
      return {
        ...state,
        ai: { ...state.ai, status: 'success' },
      };
    }

    case 'AI_PREFILL_ERROR': {
      return {
        ...state,
        ai: { ...state.ai, status: 'error' },
      };
    }

    case 'CLEAR_ERRORS': {
      return state;
    }

    default:
      return state;
  }
}

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

/**
 * Derives whether all required fields have values (for Next-button enablement).
 */
function isFormValid(form: ICreateMatterFormState): boolean {
  return form.matterTypeId !== '' && form.practiceAreaId !== '' && form.matterName.trim() !== '';
}

// ---------------------------------------------------------------------------
// Styles
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalL,
  },

  // -- Step header --
  headerRow: {
    display: 'flex',
    alignItems: 'flex-start',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalM,
  },
  headerText: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
  },
  stepTitle: {
    color: tokens.colorNeutralForeground1,
  },
  stepSubtitle: {
    color: tokens.colorNeutralForeground3,
  },

  // -- AI Pre-filled badge --
  aiBadge: {
    flexShrink: 0,
    marginTop: tokens.spacingVerticalXS,
  },

  // -- 2-column grid --
  formGrid: {
    display: 'grid',
    gridTemplateColumns: '1fr 1fr',
    gap: `${tokens.spacingVerticalL} ${tokens.spacingHorizontalL}`,
  },

  // Fields that should span both columns
  fullWidth: {
    gridColumn: '1 / -1',
  },

  // -- Field label row (label + optional AI tag) --
  labelRow: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalXXS,
  },

  // -- Summary section --
  summaryHeader: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalM,
  },

  // -- Skeleton items --
  skeletonField: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
  },
  skeletonLabel: {
    width: '120px',
    height: '16px',
  },
  skeletonInput: {
    width: '100%',
    height: '32px',
  },
  skeletonTextareaLg: {
    width: '100%',
    height: '100px',
  },
});

// ---------------------------------------------------------------------------
// Sub-components
// ---------------------------------------------------------------------------

/** Skeleton placeholder for a single-line input field during AI loading. */
const FieldSkeleton: React.FC<{ large?: boolean }> = ({ large }) => {
  const styles = useStyles();
  return (
    <Skeleton className={styles.skeletonField}>
      <SkeletonItem className={styles.skeletonLabel} />
      <SkeletonItem className={large ? styles.skeletonTextareaLg : styles.skeletonInput} />
    </Skeleton>
  );
};

// ---------------------------------------------------------------------------
// CreateRecordStep (exported)
// ---------------------------------------------------------------------------

export const CreateRecordStep: React.FC<ICreateRecordStepProps> = ({
  dataService,
  uploadedFileNames: _uploadedFileNames,
  uploadedFiles,
  hostStagedFiles,
  prefillSession,
  onValidChange,
  onSubmit,
  initialFormValues,
  authenticatedFetch,
  bffBaseUrl,
  navigationService,
}) => {
  const styles = useStyles();

  // -- Reducer --
  // Start from the parent's values: on a first mount they are empty or the hand-off seed, on a remount (the user
  // navigated back) they are what the user left, a cleared Matter Name included (#4272).
  const hasInitialValues = initialFormValues && initialFormValues.matterName.trim() !== '';
  // The "AI" marks come back from the wizard session in the same way (#4812).
  const [state, dispatch] = React.useReducer(combinedReducer, undefined, (): ICombinedState => {
    const initialForm = initialFormValues ? { ...initialFormValues } : buildInitialFormState();
    return {
      form: initialForm,
      ai: { status: 'idle', prefilledFields: getSessionAiFields(prefillSession, initialForm) },
    };
  });

  const { form, ai } = state;

  // -- AI summary generation state --
  const [isGeneratingSummary, setIsGeneratingSummary] = React.useState(false);
  const [summaryDraftFailed, setSummaryDraftFailed] = React.useState(false);

  // -- Notify parent of validity changes --
  const valid = isFormValid(form);
  React.useEffect(() => {
    onValidChange(valid);
  }, [valid, onValidChange]);

  // -- Emit latest form values to parent on every change --
  const onSubmitRef = React.useRef(onSubmit);
  React.useEffect(() => {
    onSubmitRef.current = onSubmit;
  }, [onSubmit]);

  React.useEffect(() => {
    onSubmitRef.current(form);
  }, [form]);

  // SET_FIELD and SET_LOOKUP from here are the user's own changes ("Generate with AI" included): a later pre-fill run
  // leaves those fields alone (#4272). A lookup is recorded under its name field, which covers its id too.
  const editField = React.useCallback(
    (action: Extract<FormAction, { type: 'SET_FIELD' | 'SET_LOOKUP' }>) => {
      prefillSession?.editedFields.add(action.type === 'SET_FIELD' ? action.field : action.nameField);
      dispatch(action);
    },
    [prefillSession]
  );

  // -- AI Pre-fill via shared hook --
  const handlePrefillApply = React.useCallback((resolved: IResolvedPrefillFields, _prefilledFieldNames: string[]) => {
    const fields: IAiPrefillFields = {};
    for (const [key, value] of Object.entries(resolved)) {
      if (typeof value === 'string') {
        (fields as Record<string, string>)[key] = value;
      } else {
        // Lookup resolved: set both id and name fields
        // e.g., matterTypeName -> { id, name } -> set matterTypeId + matterTypeName
        // Normalize the resolved lookup id at ingestion so a brace-wrapped GUID
        // (from an Xrm-sourced resolver) never reaches the create @odata.bind.
        const idKey = key.replace(/Name$/, 'Id');
        (fields as Record<string, string>)[idKey] = cleanGuid(value.id);
        (fields as Record<string, string>)[key] = value.name;
      }
    }
    if (Object.keys(fields).length > 0) {
      dispatch({ type: 'APPLY_AI_PREFILL', fields });
    }
    dispatch({ type: 'AI_PREFILL_SUCCESS' });
  }, []);

  const prefill = useAiPrefill({
    endpoint: PREFILL_PATH,
    uploadedFiles,
    // mcp-r3 task 030: files the host holds; the pre-fill sends their ids, not bytes. Omitted → uploadedFiles.
    hostStagedFiles,
    authenticatedFetch,
    bffBaseUrl,
    fieldExtractor: data => ({
      textFields: {
        matterName: data.matterName as string | undefined,
        summary: data.summary as string | undefined,
      },
      lookupFields: {
        // BFF may return old or new field names -- handle both
        matterTypeName: (data.matterTypeName || data.matterType) as string | undefined,
        practiceAreaName: (data.practiceAreaName || data.practiceArea) as string | undefined,
        assignedAttorneyName: data.assignedAttorneyName as string | undefined,
        assignedParalegalName: data.assignedParalegalName as string | undefined,
        assignedOutsideCounselName: data.assignedOutsideCounselName as string | undefined,
      },
    }),
    lookupResolvers: {
      matterTypeName: v => searchMatterTypes(dataService, v),
      practiceAreaName: v => searchPracticeAreas(dataService, v),
      assignedAttorneyName: v => searchContactsAsLookup(dataService, v),
      assignedParalegalName: v => searchContactsAsLookup(dataService, v),
      assignedOutsideCounselName: v => searchOrganizationsAsLookup(dataService, v),
    },
    onApply: handlePrefillApply,
    // Skip the native pre-fill ONLY when the form was seeded (Assistant hand-off draft)
    // AND there is no file to analyze. When a file IS present — including one carried by
    // the Assistant create-flow hand-off (W-2/W-5 file leg) — run the native pre-fill so
    // it profiles the file: fills matter type / practice area + name / description and
    // shows the "AI Pre-filled" badge + per-field AI tags, exactly like a direct open
    // (assistant-enhancements-r1 UAT W-3). The file arrives async, so `skipIfInitialized`
    // flips false once it lands and the (re-evaluated) hook then runs.
    // mcp-r3 task 030: a host-staged file counts as a file to analyze.
    skipIfInitialized: !hostStagedFiles?.length && !!hasInitialValues && uploadedFiles.length === 0,
    // #4272 (and task 030 fix 1 for host files): a Back-then-Next remount does not re-run an applied pre-fill.
    session: prefillSession,
    logPrefix: 'CreateMatter',
  });

  // Sync hook status with reducer for loading/error states
  React.useEffect(() => {
    if (prefill.status === 'loading') {
      dispatch({ type: 'AI_PREFILL_LOADING' });
    } else if (prefill.status === 'error') {
      dispatch({ type: 'AI_PREFILL_ERROR' });
    }
  }, [prefill.status]);

  // -- Lookup search callbacks (stable refs) --

  const handleSearchMatterTypes = React.useCallback(
    (query: string) => searchMatterTypes(dataService, query),
    [dataService]
  );

  const handleSearchPracticeAreas = React.useCallback(
    (query: string) => searchPracticeAreas(dataService, query),
    [dataService]
  );

  const _handleSearchAttorneys = React.useCallback(
    (query: string) => searchContactsAsLookup(dataService, query),
    [dataService]
  );

  const _handleSearchParalegals = React.useCallback(
    (query: string) => searchContactsAsLookup(dataService, query),
    [dataService]
  );

  const _handleSearchOutsideCounsel = React.useCallback(
    (query: string) => searchOrganizationsAsLookup(dataService, query),
    [dataService]
  );

  // -- Lookup change handlers --

  const handleMatterTypeChange = React.useCallback(
    (item: ILookupItem | null) => {
      editField({
        type: 'SET_LOOKUP',
        idField: 'matterTypeId',
        nameField: 'matterTypeName',
        id: item?.id ?? '',
        name: item?.name ?? '',
      });
    },
    [editField]
  );

  const handlePracticeAreaChange = React.useCallback(
    (item: ILookupItem | null) => {
      editField({
        type: 'SET_LOOKUP',
        idField: 'practiceAreaId',
        nameField: 'practiceAreaName',
        id: item?.id ?? '',
        name: item?.name ?? '',
      });
    },
    [editField]
  );

  const _handleAttorneyChange = React.useCallback(
    (item: ILookupItem | null) => {
      editField({
        type: 'SET_LOOKUP',
        idField: 'assignedAttorneyId',
        nameField: 'assignedAttorneyName',
        id: item?.id ?? '',
        name: item?.name ?? '',
      });
    },
    [editField]
  );

  const _handleParalegalChange = React.useCallback(
    (item: ILookupItem | null) => {
      editField({
        type: 'SET_LOOKUP',
        idField: 'assignedParalegalId',
        nameField: 'assignedParalegalName',
        id: item?.id ?? '',
        name: item?.name ?? '',
      });
    },
    [editField]
  );

  const _handleOutsideCounselChange = React.useCallback(
    (item: ILookupItem | null) => {
      editField({
        type: 'SET_LOOKUP',
        idField: 'assignedOutsideCounselId',
        nameField: 'assignedOutsideCounselName',
        id: item?.id ?? '',
        name: item?.name ?? '',
      });
    },
    [editField]
  );

  // -- Text field change handler --

  const handleFieldChange = React.useCallback(
    (field: keyof ICreateMatterFormState) => (e: React.ChangeEvent<HTMLInputElement | HTMLTextAreaElement>) => {
      editField({ type: 'SET_FIELD', field, value: e.target.value });
    },
    [editField]
  );

  // -- AI Summary generation --

  // A draft that finishes after the step is gone (Back) must not mark the field as edited: its text went nowhere.
  const mountedRef = React.useRef(true);
  React.useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  const handleGenerateSummary = React.useCallback(async () => {
    setIsGeneratingSummary(true);
    setSummaryDraftFailed(false);
    try {
      const result = await fetchAiDraftSummary(
        form.matterName,
        form.matterTypeName,
        form.practiceAreaName,
        authenticatedFetch,
        bffBaseUrl
      );
      if (!mountedRef.current) return;
      // A failed draft (rate limit, AI disabled, timeout, network) leaves the user's text as it is.
      if (result.isFallback) {
        setSummaryDraftFailed(true);
      } else {
        editField({ type: 'SET_FIELD', field: 'summary', value: result.summary });
      }
    } finally {
      setIsGeneratingSummary(false);
    }
  }, [form.matterName, form.matterTypeName, form.practiceAreaName, authenticatedFetch, bffBaseUrl, editField]);

  // -- Derived --
  const isLoading = ai.status === 'loading';
  const hasAnyPrefill = !isLoading && ai.prefilledFields.size > 0;

  const isAiField = (field: keyof ICreateMatterFormState): boolean => ai.prefilledFields.has(field);

  // Build lookup value objects from form state
  const matterTypeValue: ILookupItem | null = form.matterTypeId
    ? { id: form.matterTypeId, name: form.matterTypeName }
    : null;

  const practiceAreaValue: ILookupItem | null = form.practiceAreaId
    ? { id: form.practiceAreaId, name: form.practiceAreaName }
    : null;

  const _attorneyValue: ILookupItem | null = form.assignedAttorneyId
    ? { id: form.assignedAttorneyId, name: form.assignedAttorneyName }
    : null;

  const _paralegalValue: ILookupItem | null = form.assignedParalegalId
    ? { id: form.assignedParalegalId, name: form.assignedParalegalName }
    : null;

  const _outsideCounselValue: ILookupItem | null = form.assignedOutsideCounselId
    ? { id: form.assignedOutsideCounselId, name: form.assignedOutsideCounselName }
    : null;

  /**
   * Renders the label for a text field with optional required mark and AI tag.
   */
  const renderLabel = (text: string, field: keyof ICreateMatterFormState, required?: boolean): React.ReactElement => (
    <span className={styles.labelRow}>
      {text}
      {required && (
        <span aria-hidden="true" style={{ color: tokens.colorPaletteRedForeground1 }}>
          {' *'}
        </span>
      )}
      {isAiField(field) && <AiFieldTag />}
    </span>
  );

  // -- Render --
  return (
    <div className={styles.root}>
      {/* Step header */}
      <div className={styles.headerRow}>
        <div className={styles.headerText}>
          <Text as="h2" size={500} weight="semibold" className={styles.stepTitle}>
            Enter Info
          </Text>
          <Text size={200} className={styles.stepSubtitle}>
            {isLoading
              ? 'Analysing uploaded documents\u2026'
              : 'Fill in the matter details. Required fields are marked with *.'}
          </Text>
        </div>

        {hasAnyPrefill && (
          <Badge className={styles.aiBadge} appearance="tint" color="brand" icon={<span aria-hidden="true" />}>
            AI Pre-filled
          </Badge>
        )}
      </div>

      {/* 2-column form grid */}
      {isLoading ? (
        <div className={styles.formGrid}>
          <FieldSkeleton />
          <FieldSkeleton />
          <div className={styles.fullWidth}>
            <FieldSkeleton />
          </div>
          <div className={styles.fullWidth}>
            <FieldSkeleton large />
          </div>
        </div>
      ) : (
        <div className={styles.formGrid}>
          {/* -- Row 1: Matter Type + Practice Area -- */}

          <DataverseLookupField
            label="Matter Type"
            required
            entityType="sprk_mattertype_ref"
            value={matterTypeValue}
            onChange={handleMatterTypeChange}
            navigationService={navigationService}
            onSearch={handleSearchMatterTypes}
            placeholder="Search matter types..."
            labelExtra={isAiField('matterTypeId') ? <AiFieldTag /> : undefined}
            minSearchLength={1}
          />

          <DataverseLookupField
            label="Practice Area"
            required
            entityType="sprk_practicearea_ref"
            value={practiceAreaValue}
            onChange={handlePracticeAreaChange}
            navigationService={navigationService}
            onSearch={handleSearchPracticeAreas}
            placeholder="Search practice areas..."
            labelExtra={isAiField('practiceAreaId') ? <AiFieldTag /> : undefined}
            minSearchLength={1}
          />

          {/* -- Row 2: Matter Name (full width) -- */}

          <Field className={styles.fullWidth} label={renderLabel('Matter Name', 'matterName', true)} required>
            <Input
              value={form.matterName}
              onChange={handleFieldChange('matterName')}
              placeholder="Enter matter name"
              aria-label="Matter Name"
            />
          </Field>

          {/* -- Row 3: Matter Description -- full width with AI generate -- */}

          <div className={styles.fullWidth}>
            <div className={styles.summaryHeader}>
              {renderLabel('Matter Description', 'summary')}
              <Button
                appearance="subtle"
                size="small"
                icon={isGeneratingSummary ? <Spinner size="extra-tiny" /> : <SparkleRegular />}
                onClick={handleGenerateSummary}
                disabled={isGeneratingSummary || !form.matterName.trim()}
                aria-label="Generate description with AI"
              >
                {isGeneratingSummary ? 'Generating\u2026' : 'Generate with AI'}
              </Button>
            </div>
            {summaryDraftFailed && (
              <MessageBar intent="warning" style={{ marginTop: tokens.spacingVerticalXS }}>
                <MessageBarBody>{AI_DRAFT_UNAVAILABLE_MESSAGE}</MessageBarBody>
              </MessageBar>
            )}
            <Textarea
              value={form.summary}
              onChange={handleFieldChange('summary')}
              placeholder="Brief description of the matter, its background, and objectives"
              rows={11}
              resize="vertical"
              aria-label="Matter Description"
              style={{ marginTop: tokens.spacingVerticalXS, width: '100%' }}
            />
          </div>
        </div>
      )}
    </div>
  );
};

export { CreateRecordStep as default };
