/**
 * CreateProjectStep.tsx
 * Form step for the "Create New Project" wizard — 2-column grid with lookup fields.
 *
 * Mirrors CreateMatter/CreateRecordStep with AI pre-fill support:
 *   - On mount, sends uploaded files to BFF /workspace/projects/pre-fill
 *   - AI-extracted display names are fuzzy-matched against Dataverse lookups
 *   - Pre-filled fields show "AI" badge via AiFieldTag
 *   - Skeleton loading state while AI is processing
 *
 * Layout (CSS Grid):
 *   +---------------------------+------------------------------+
 *   |  Project Type (lookup)    |  Practice Area (lookup)       |
 *   +---------------------------+------------------------------+
 *   |  Project Name (Input, full-width) *                       |
 *   +---------------------------+------------------------------+
 *   |  Project Description (Textarea, full-width, optional)     |
 *   +----------------------------------------------------------+
 *
 * Form validation:
 *   Required: Project Name (non-empty after trim)
 *   -> `onValidChange(true)` emitted when projectName has a value
 *
 * "Generate with AI" (task 239, owner UAT round 4 A1): mirrors Create Matter's button — enabled once the
 * Project Name is entered, drafts the description through the shared streamAiDraftDescription helper
 * (POST /api/workspace/matters/ai-summary with recordKind "project"), the user edits the result.
 *
 * Constraints:
 *   - Fluent v9 only: Input, Textarea, Field, Text, Skeleton, Badge, Button, Spinner
 *   - makeStyles with semantic tokens — ZERO hardcoded colours
 *   - Supports light, dark, and high-contrast modes
 */

import * as React from 'react';
import {
  Badge,
  Button,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  Skeleton,
  SkeletonItem,
  Spinner,
  Text,
  Textarea,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { SparkleRegular } from '@fluentui/react-icons';
import { ICreateProjectFormState, EMPTY_PROJECT_FORM } from './projectFormTypes';
import { ProjectService } from './projectService';
import { AI_DRAFT_UNAVAILABLE_MESSAGE, streamAiDraftDescription } from '../CreateMatterWizard/matterService';
import { DataverseLookupField } from '../LookupField';
import { AiFieldTag } from '../AiFieldTag';
import { SecureProjectSection } from './SecureProjectSection';
import type { ILookupItem } from '../../types/LookupTypes';
import type { IDataService, INavigationService } from '../../types/serviceInterfaces';
import type { IHostStagedFile, IUploadedFile } from '../FileUpload/fileUploadTypes';
import {
  getSessionAiFields,
  useAiPrefill,
  type IAiPrefillSession,
  type IResolvedPrefillFields,
} from '../../hooks/useAiPrefill';

// ---------------------------------------------------------------------------
// Constants
// ---------------------------------------------------------------------------

const PREFILL_PATH = '/api/workspace/projects/pre-fill';

/**
 * Stand-in for a missing host `authenticatedFetch` (mcp-r3 task 027, FR-16 / ADR-012): the pre-fill reaches the BFF
 * only through the injected seam, never the browser's global fetch. It is never called — the pre-fill is skipped when
 * the host passes no `authenticatedFetch` (see `skipIfInitialized` below) — and rejects if it ever were.
 */
const NO_AUTHENTICATED_FETCH = (): Promise<Response> =>
  Promise.reject(new Error('CreateProjectStep: no authenticatedFetch; AI pre-fill is unavailable'));

// ---------------------------------------------------------------------------
// Props
// ---------------------------------------------------------------------------

export interface ICreateProjectStepProps {
  /** IDataService reference for Dataverse lookup queries. */
  dataService: IDataService;
  /** Called when form validity changes. Parent uses this to enable/disable Next. */
  onValidChange: (isValid: boolean) => void;
  /** Called on every form change with the latest form values. */
  onFormValues: (values: ICreateProjectFormState) => void;
  /**
   * Actual uploaded file objects from Step 1. Needed for multipart/form-data
   * upload to the BFF AI pre-fill endpoint. Empty array if no files uploaded.
   */
  uploadedFiles?: IUploadedFile[];
  /**
   * Files the host already holds (spaarkeai-mcp-bff-api-r3 task 030): when non-empty the AI pre-fill runs from these
   * (their ids, through `authenticatedFetch`) instead of `uploadedFiles`. Omitted: the pre-fill uses `uploadedFiles`.
   */
  hostStagedFiles?: ReadonlyArray<IHostStagedFile>;
  /**
   * The wizard's pre-fill session (#4272; `useAiPrefill`): this step records the fields the user changes in it, so a
   * Back-then-Next remount neither re-runs an applied pre-fill nor overwrites them. Omitted: every mount pre-fills.
   */
  prefillSession?: IAiPrefillSession;
  /**
   * Initial form values from the parent. When provided with non-empty values
   * (e.g. on remount after navigating back), the step initialises from these
   * instead of starting empty. This preserves user edits and Assign Resources
   * overrides that were written to the parent's form state.
   */
  initialFormValues?: ICreateProjectFormState;
  /** MSAL-backed authenticated fetch function for BFF API calls. */
  authenticatedFetch?: typeof fetch;
  /** BFF API base URL. */
  bffBaseUrl?: string;
  /**
   * Optional navigation service. When provided, Project Type and Practice Area
   * fields use the standard Dataverse lookup side pane (openLookup) instead of
   * the inline search-as-you-type dropdown.
   *
   * Falls back to inline LookupField when absent (e.g., BFF SPA context).
   */
  navigationService?: INavigationService;
  /**
   * True when the Matter chosen in "Associate To" is secure. A project under a secure matter is secure too, so the
   * Secure toggle is turned on and locked (preview only; the server decides the create).
   */
  parentSecure?: boolean;
}

// ---------------------------------------------------------------------------
// AI pre-fill types (local)
// ---------------------------------------------------------------------------

type AiPrefillStatus = 'idle' | 'loading' | 'success' | 'error';

interface IAiPrefillState {
  status: AiPrefillStatus;
  prefilledFields: Set<keyof ICreateProjectFormState>;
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

  // ── Step header ──────────────────────────────────────────────────────────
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

  // ── AI Pre-filled badge ───────────────────────────────────────────────────
  aiBadge: {
    flexShrink: 0,
    marginTop: tokens.spacingVerticalXS,
  },

  // ── 2-column grid ─────────────────────────────────────────────────────────
  formGrid: {
    display: 'grid',
    gridTemplateColumns: '1fr 1fr',
    gap: `${tokens.spacingVerticalL} ${tokens.spacingHorizontalL}`,
  },

  // Fields that should span both columns
  fullWidth: {
    gridColumn: '1 / -1',
  },

  // ── Description header: label on the left, "Generate with AI" on the right (mirrors Create Matter) ──
  descriptionHeader: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalM,
  },
  labelRow: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalXXS,
  },

  // ── Skeleton items ────────────────────────────────────────────────────────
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
// Helpers
// ---------------------------------------------------------------------------

function isFormValid(form: ICreateProjectFormState): boolean {
  return form.projectName.trim() !== '';
}

// ---------------------------------------------------------------------------
// CreateProjectStep (exported)
// ---------------------------------------------------------------------------

export const CreateProjectStep: React.FC<ICreateProjectStepProps> = ({
  dataService,
  onValidChange,
  onFormValues,
  uploadedFiles = [],
  hostStagedFiles,
  prefillSession,
  initialFormValues,
  authenticatedFetch: authFetch,
  bffBaseUrl,
  navigationService,
  parentSecure = false,
}) => {
  const styles = useStyles();

  // ── Form state ──────────────────────────────────────────────────────────
  // Start from the parent's values: on a first mount they are empty or the hand-off seed, on a remount (the user
  // navigated back) they are what the user left, a cleared Project Name included (#4272).
  const hasInitialValues = initialFormValues && initialFormValues.projectName.trim() !== '';
  const [formState, setFormState] = React.useState<ICreateProjectFormState>(() =>
    initialFormValues ? { ...initialFormValues } : { ...EMPTY_PROJECT_FORM }
  );

  // ── AI draft description (task 239) ─────────────────────────────────────
  const [isGeneratingDescription, setIsGeneratingDescription] = React.useState(false);
  const [descriptionDraftFailed, setDescriptionDraftFailed] = React.useState(false);
  // The button needs a host to call; without one (a host that wires neither prop) it is hidden.
  const canGenerateDescription = !!authFetch && !!bffBaseUrl;

  // ── AI pre-fill state ───────────────────────────────────────────────────
  // On a remount the "AI" marks come back from the wizard session (#4812).
  const [aiState, setAiState] = React.useState<IAiPrefillState>(() => ({
    status: 'idle',
    prefilledFields: getSessionAiFields(prefillSession, formState),
  }));

  // ── Service ref (stable across re-renders) ─────────────────────────────
  const serviceRef = React.useRef<ProjectService>(new ProjectService(dataService));
  React.useEffect(() => {
    serviceRef.current = new ProjectService(dataService);
  }, [dataService]);

  // ── Notify parent of validity changes ──────────────────────────────────
  const valid = isFormValid(formState);
  React.useEffect(() => {
    onValidChange(valid);
  }, [valid, onValidChange]);

  // ── Emit latest form values to parent on every change ──────────────────
  const onFormValuesRef = React.useRef(onFormValues);
  React.useEffect(() => {
    onFormValuesRef.current = onFormValues;
  }, [onFormValues]);

  React.useEffect(() => {
    onFormValuesRef.current(formState);
  }, [formState]);

  // The user's own change to a pre-fill field ("Generate with AI" included): a later run leaves it alone (#4272).
  // A lookup is recorded under its name field, which covers its id too.
  const editFields = React.useCallback(
    (
      field: 'projectName' | 'description' | 'projectTypeName' | 'practiceAreaName',
      updates: Partial<ICreateProjectFormState>
    ) => {
      prefillSession?.editedFields.add(field);
      setFormState(prev => ({ ...prev, ...updates }));
    },
    [prefillSession]
  );

  // ── AI Pre-fill via shared hook ────────────────────────────────────────
  const handlePrefillApply = React.useCallback((resolved: IResolvedPrefillFields, _prefilledFieldNames: string[]) => {
    const updates: Partial<ICreateProjectFormState> = {};
    const pfFields = new Set<keyof ICreateProjectFormState>();

    for (const [key, value] of Object.entries(resolved)) {
      if (typeof value === 'string') {
        (updates as Record<string, string>)[key] = value;
        pfFields.add(key as keyof ICreateProjectFormState);
        // A lookup name with no matching row: drop the earlier row's id, or the form would show the new name and save
        // the old row.
        const idKey = key.replace(/Name$/, 'Id');
        if (idKey !== key && idKey in EMPTY_PROJECT_FORM) (updates as Record<string, string>)[idKey] = '';
      } else {
        // Lookup resolved: set both id and name fields
        const idKey = key.replace(/Name$/, 'Id');
        (updates as Record<string, string>)[idKey] = value.id;
        (updates as Record<string, string>)[key] = value.name;
        pfFields.add(idKey as keyof ICreateProjectFormState);
      }
    }

    if (Object.keys(updates).length > 0) {
      setFormState(prev => ({ ...prev, ...updates }));
    }
    // A run that found nothing leaves the earlier AI values in the form, so their marks stay too (#4812).
    setAiState(prev => ({ status: 'success', prefilledFields: pfFields.size > 0 ? pfFields : prev.prefilledFields }));
  }, []);

  // The AI pre-fill runs only through the host's authenticatedFetch (mcp-r3 task 027): with none it is skipped, and
  // nothing is sent through the global fetch.
  const prefill = useAiPrefill({
    endpoint: PREFILL_PATH,
    uploadedFiles,
    // mcp-r3 task 030: files the host holds; the pre-fill sends their ids, not bytes. Omitted → uploadedFiles.
    hostStagedFiles,
    authenticatedFetch: authFetch ?? NO_AUTHENTICATED_FETCH,
    bffBaseUrl: bffBaseUrl ?? '',
    fieldExtractor: data => ({
      textFields: {
        projectName: data.projectName as string | undefined,
        description: data.description as string | undefined,
      },
      lookupFields: {
        projectTypeName: data.projectTypeName as string | undefined,
        practiceAreaName: data.practiceAreaName as string | undefined,
        assignedAttorneyName: data.assignedAttorneyName as string | undefined,
        assignedParalegalName: data.assignedParalegalName as string | undefined,
        assignedOutsideCounselName: data.assignedOutsideCounselName as string | undefined,
      },
    }),
    lookupResolvers: {
      projectTypeName: v => serviceRef.current.searchProjectTypes(v),
      practiceAreaName: v => serviceRef.current.searchPracticeAreas(v),
      assignedAttorneyName: v => serviceRef.current.searchContacts(v),
      assignedParalegalName: v => serviceRef.current.searchContacts(v),
      assignedOutsideCounselName: v => serviceRef.current.searchOrganizations(v),
    },
    onApply: handlePrefillApply,
    // UAT #1 (W-3 parity, 2026-07-18): a hand-off launch pre-fills the form from the
    // drafted seed AND carries the source file. Skip the native pre-fill only when the
    // form was seeded AND no file is present; when a carried file IS present, let the
    // wizard re-profile it (fills project-type / practice-area + shows the AI badges) —
    // useAiPrefill re-evaluates this per run, so an async-arriving file still triggers it.
    // mcp-r3 task 027: no authenticatedFetch → no pre-fill (it used to fall back to the global fetch).
    // mcp-r3 task 030: a host-staged file counts as a file to analyze.
    skipIfInitialized: !authFetch || (!hostStagedFiles?.length && !!hasInitialValues && uploadedFiles.length === 0),
    // #4272 (and task 030 fix 1 for host files): a Back-then-Next remount does not re-run an applied pre-fill.
    session: prefillSession,
    logPrefix: 'CreateProject',
  });

  // Sync hook status with local AI state for loading/error display
  React.useEffect(() => {
    const status = prefill.status;
    if (status === 'loading' || status === 'error') setAiState(prev => ({ ...prev, status }));
  }, [prefill.status]);

  // ── Lookup search callbacks (stable refs) ──────────────────────────────

  const handleSearchProjectTypes = React.useCallback(
    (query: string) => serviceRef.current.searchProjectTypes(query),
    []
  );

  const handleSearchPracticeAreas = React.useCallback(
    (query: string) => serviceRef.current.searchPracticeAreas(query),
    []
  );

  // ── Lookup change handlers ─────────────────────────────────────────────

  const handleProjectTypeChange = React.useCallback(
    (item: ILookupItem | null) => {
      editFields('projectTypeName', { projectTypeId: item?.id ?? '', projectTypeName: item?.name ?? '' });
    },
    [editFields]
  );

  const handlePracticeAreaChange = React.useCallback(
    (item: ILookupItem | null) => {
      editFields('practiceAreaName', { practiceAreaId: item?.id ?? '', practiceAreaName: item?.name ?? '' });
    },
    [editFields]
  );

  // ── Text field change handlers ─────────────────────────────────────────

  const handleProjectNameChange = React.useCallback(
    (e: React.ChangeEvent<HTMLInputElement>) => editFields('projectName', { projectName: e.target.value }),
    [editFields]
  );

  const handleDescriptionChange = React.useCallback(
    (e: React.ChangeEvent<HTMLTextAreaElement>) => editFields('description', { description: e.target.value }),
    [editFields]
  );

  // A draft that finishes after the step is gone (Back) must not mark the field as edited: its text went nowhere.
  const mountedRef = React.useRef(true);
  React.useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  // "Generate with AI": drafts the description from the name, type and practice area; the user edits the result.
  // A failed draft (rate limit, AI disabled, timeout, network) leaves the user's text as it is and shows a warning.
  const handleGenerateDescription = React.useCallback(async () => {
    setIsGeneratingDescription(true);
    setDescriptionDraftFailed(false);
    try {
      const result = await streamAiDraftDescription(
        {
          kind: 'project',
          name: formState.projectName,
          type: formState.projectTypeName,
          practiceArea: formState.practiceAreaName,
        },
        {},
        undefined,
        authFetch,
        bffBaseUrl
      );
      if (!mountedRef.current) return;
      if (result.isFallback) {
        setDescriptionDraftFailed(true);
      } else {
        editFields('description', { description: result.summary });
      }
    } finally {
      setIsGeneratingDescription(false);
    }
  }, [formState.projectName, formState.projectTypeName, formState.practiceAreaName, authFetch, bffBaseUrl, editFields]);

  const handleSecureChange = React.useCallback((value: boolean) => {
    setFormState(prev => ({ ...prev, isSecure: value }));
  }, []);

  // A secure parent matter: the project is secure too, so the form value follows (the toggle is locked on).
  React.useEffect(() => {
    if (parentSecure) setFormState(prev => (prev.isSecure ? prev : { ...prev, isSecure: true }));
  }, [parentSecure]);

  // ── Derived ───────────────────────────────────────────────────────────
  const isLoading = aiState.status === 'loading';
  const hasAnyPrefill = !isLoading && aiState.prefilledFields.size > 0;

  const isAiField = (field: keyof ICreateProjectFormState): boolean => aiState.prefilledFields.has(field);

  // Build lookup value objects from form state
  const projectTypeValue: ILookupItem | null = formState.projectTypeId
    ? { id: formState.projectTypeId, name: formState.projectTypeName }
    : null;

  const practiceAreaValue: ILookupItem | null = formState.practiceAreaId
    ? { id: formState.practiceAreaId, name: formState.practiceAreaName }
    : null;

  // ── Render ─────────────────────────────────────────────────────────────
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
              : 'Fill in the project details. Required fields are marked with *.'}
          </Text>
        </div>

        {hasAnyPrefill && (
          <Badge className={styles.aiBadge} appearance="tint" color="brand" icon={<span aria-hidden="true" />}>
            AI Pre-filled
          </Badge>
        )}
      </div>

      {/* ── Secure Project toggle ── */}
      {!isLoading && (
        <SecureProjectSection
          isSecure={formState.isSecure}
          onSecureChange={handleSecureChange}
          lockedOn={parentSecure}
        />
      )}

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
          {/* ── Row 1: Project Type + Practice Area ── */}

          <DataverseLookupField
            label="Project Type"
            entityType="sprk_projecttype_ref"
            value={projectTypeValue}
            onChange={handleProjectTypeChange}
            navigationService={navigationService}
            onSearch={handleSearchProjectTypes}
            placeholder="Search project types..."
            labelExtra={isAiField('projectTypeId') ? <AiFieldTag /> : undefined}
            minSearchLength={1}
          />

          <DataverseLookupField
            label="Practice Area"
            entityType="sprk_practicearea_ref"
            value={practiceAreaValue}
            onChange={handlePracticeAreaChange}
            navigationService={navigationService}
            onSearch={handleSearchPracticeAreas}
            placeholder="Search practice areas..."
            labelExtra={isAiField('practiceAreaId') ? <AiFieldTag /> : undefined}
            minSearchLength={1}
          />

          {/* ── Row 2: Project Name (full width, required) ── */}

          <Field
            className={styles.fullWidth}
            label={
              <span>
                Project Name
                <span aria-hidden="true" style={{ color: tokens.colorPaletteRedForeground1 }}>
                  {' *'}
                </span>
                {isAiField('projectName') && <AiFieldTag />}
              </span>
            }
            required
          >
            <Input
              value={formState.projectName}
              onChange={handleProjectNameChange}
              placeholder="Enter project name"
              aria-label="Project Name"
            />
          </Field>

          {/* ── Row 3: Project Description (full width, optional) ── */}

          <div className={styles.fullWidth}>
            <div className={styles.descriptionHeader}>
              <span className={styles.labelRow}>
                Project Description
                {isAiField('description') && <AiFieldTag />}
              </span>
              {canGenerateDescription && (
                <Button
                  appearance="subtle"
                  size="small"
                  icon={isGeneratingDescription ? <Spinner size="extra-tiny" /> : <SparkleRegular />}
                  onClick={handleGenerateDescription}
                  disabled={isGeneratingDescription || !formState.projectName.trim()}
                  aria-label="Generate description with AI"
                >
                  {isGeneratingDescription ? 'Generating\u2026' : 'Generate with AI'}
                </Button>
              )}
            </div>
            {descriptionDraftFailed && (
              <MessageBar intent="warning" style={{ marginTop: tokens.spacingVerticalXS }}>
                <MessageBarBody>{AI_DRAFT_UNAVAILABLE_MESSAGE}</MessageBarBody>
              </MessageBar>
            )}
            <Textarea
              value={formState.description}
              onChange={handleDescriptionChange}
              placeholder="Brief description of the project, its objectives, and scope"
              rows={11}
              resize="vertical"
              aria-label="Project Description"
              style={{ marginTop: tokens.spacingVerticalXS, width: '100%' }}
            />
          </div>
        </div>
      )}
    </div>
  );
};

export { CreateProjectStep as default };
