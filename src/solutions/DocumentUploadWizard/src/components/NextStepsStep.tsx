/**
 * NextStepsStep.tsx
 * Step after Processing — checkbox card selection for optional follow-on
 * actions after file upload.
 *
 * Layout:
 *   ┌─────────────────────────────────────────────────────────────────────┐
 *   │  Next Steps                                                         │
 *   │  Optionally select follow-on actions after uploading your files.    │
 *   │                                                                     │
 *   │  ┌─────────────────┐ ┌─────────────────┐ ┌─────────────────┐      │
 *   │  │ ☐  Send Email   │ │ ☐  Work on      │ │ ☐  Find         │      │
 *   │  │    Share docs   │ │    Analysis      │ │    Similar      │      │
 *   │  └─────────────────┘ └─────────────────┘ └─────────────────┘      │
 *   └─────────────────────────────────────────────────────────────────────┘
 *
 * Dynamic step injection:
 *   - "Send Email" → injects DocumentEmailStep
 *   - "Work on Analysis" → injects inline PlaybookCardGrid (pick playbook →
 *       create analysis → open workspace in new tab)
 *   - "Find Similar" → injects document picker + opens Find Similar in new tab
 *
 * @see ADR-021  - Fluent UI v9 design system
 * @see ADR-006  - Code Pages for standalone dialogs
 */

import * as React from "react";
import {
    Card,
    Text,
    Button,
    Link,
    Spinner,
    MessageBar,
    MessageBarBody,
    makeStyles,
    tokens,
    mergeClasses,
} from "@fluentui/react-components";
import {
    MailRegular,
    BrainCircuitRegular,
    DocumentSearchRegular,
    CheckboxCheckedRegular,
    CheckboxUncheckedRegular,
    CheckmarkCircleRegular,
} from "@fluentui/react-icons";

import type { IWizardShellHandle, IWizardStepConfig } from "@spaarke/ui-components/components/Wizard";
import {
    PlaybookCardGrid,
    loadAllData,
    loadPlaybookScopes,
    createAndAssociate,
} from "@spaarke/ui-components/components/Playbook";
import type {
    IPlaybook,
    IPlaybookScopes,
} from "@spaarke/ui-components/components/Playbook";
// #714 (2026-08-05) renamed FindSimilarDialog (iframe viewer) → FindSimilarViewerDialog under
// components/FindSimilarViewer/. The shared-lib rename left this consumer's import stale, which
// broke the whole solution build (present on master too). Same component, corrected path/name.
import { FindSimilarViewerDialog } from "@spaarke/ui-components/components/FindSimilarViewer";
import { getXrm } from "@spaarke/ui-components/utils/xrmContext";

import type { NextStepActionId, IUploadedFile } from "../types";
import { DocumentEmailStep } from "./DocumentEmailStep";
import type { IDocumentEmailStepProps, IDocumentEmailComposeController } from "./DocumentEmailStep";
import type { IWizardContext } from "@spaarke/ui-components/components/EmailComposer";
import { DocumentPicker } from "./DocumentPicker";
import type { UploadedDocumentInfo } from "./SummaryStep";
import type { OrchestratorFileResult } from "../services/uploadOrchestrator";
import { getClientUrl } from "../services/nextStepLauncher";
import { requestFindSimilarIndexing } from "../services/findSimilarIndexing";
import type { ParentContext } from "@spaarke/ui-components/services/document-upload";
import { getAuthProvider, authenticatedFetch as spaarkeAuthenticatedFetch } from "@spaarke/auth";

// ---------------------------------------------------------------------------
// Types
// ---------------------------------------------------------------------------

export interface INextStepCardDef {
    id: NextStepActionId;
    label: string;
    description: string;
    icon: React.ReactNode;
}

export interface INextStepsStepProps {
    /** Currently selected next-step action IDs. */
    selectedNextSteps: NextStepActionId[];
    /** Called when the selection changes. */
    onNextStepsChanged: (selected: NextStepActionId[]) => void;
    /** Ref to the WizardShell handle for dynamic step injection. */
    wizardShellRef: React.RefObject<IWizardShellHandle | null>;
    /** Props for the DocumentEmailStep rendered inside the dynamic Send Email step. */
    emailStepProps: IDocumentEmailStepProps;
    /** Map of local file ID -> uploaded document info. */
    uploadedDocumentMap?: Map<string, UploadedDocumentInfo>;
    /** Uploaded files for building document picker options. */
    uploadedFiles?: IUploadedFile[];
    // `containerId: string` DELETED 2026-09-03 (task 076) — the wizard no longer resolves a
    // container at all, and neither consumer of this prop needed a session-wide one.
    /** BFF API base URL. */
    bffBaseUrl: string;
    /** Token provider for BFF API authentication. */
    bffTokenProvider: () => Promise<string>;
    /** The parent the upload was given; Find Similar's index request names the same one (#3299). */
    parentContext: ParentContext;
    /** Registers the Send-Email composer controller so the wizard can guard Finish. */
    onEmailControllerChange?: (controller: IDocumentEmailComposeController | null) => void;
}

// ---------------------------------------------------------------------------
// Card definitions
// ---------------------------------------------------------------------------

const CARD_DEFS: INextStepCardDef[] = [
    {
        id: "send-email",
        label: "Send Email",
        description: "Share uploaded documents via email.",
        icon: <MailRegular fontSize={28} />,
    },
    {
        id: "work-on-analysis",
        label: "Work on Analysis",
        description: "Start an AI analysis on uploaded documents.",
        icon: <BrainCircuitRegular fontSize={28} />,
    },
    {
        id: "find-similar",
        label: "Find Similar",
        description: "Search for similar documents across the tenant.",
        icon: <DocumentSearchRegular fontSize={28} />,
    },
];

// ---------------------------------------------------------------------------
// Dynamic step constants
// ---------------------------------------------------------------------------

export const DYNAMIC_SEND_EMAIL_STEP_ID = "dynamic-send-email";
export const DYNAMIC_WORK_ON_ANALYSIS_STEP_ID = "dynamic-work-on-analysis";
export const DYNAMIC_FIND_SIMILAR_STEP_ID = "dynamic-find-similar";

export const DYNAMIC_STEP_ID_MAP: Record<NextStepActionId, string> = {
    "send-email": DYNAMIC_SEND_EMAIL_STEP_ID,
    "work-on-analysis": DYNAMIC_WORK_ON_ANALYSIS_STEP_ID,
    "find-similar": DYNAMIC_FIND_SIMILAR_STEP_ID,
};

export const DYNAMIC_STEP_LABEL_MAP: Record<NextStepActionId, string> = {
    "send-email": "Send Email",
    "work-on-analysis": "Work on Analysis",
    "find-similar": "Find Similar",
};

const DYNAMIC_CANONICAL_ORDER = [
    DYNAMIC_SEND_EMAIL_STEP_ID,
    DYNAMIC_WORK_ON_ANALYSIS_STEP_ID,
    DYNAMIC_FIND_SIMILAR_STEP_ID,
];

// ---------------------------------------------------------------------------
// Styles
// ---------------------------------------------------------------------------

const useStyles = makeStyles({
    root: {
        display: "flex",
        flexDirection: "column",
        gap: tokens.spacingVerticalL,
    },
    headerText: {
        display: "flex",
        flexDirection: "column",
        gap: tokens.spacingVerticalXS,
    },
    stepTitle: {
        color: tokens.colorNeutralForeground1,
    },
    stepSubtitle: {
        color: tokens.colorNeutralForeground3,
    },
    cardRow: {
        display: "grid",
        gridTemplateColumns: "repeat(3, 1fr)",
        gap: tokens.spacingHorizontalM,
    },
    card: {
        cursor: "pointer",
        display: "flex",
        flexDirection: "column",
        gap: tokens.spacingVerticalS,
        padding: tokens.spacingVerticalL,
        borderTopWidth: "2px",
        borderRightWidth: "2px",
        borderBottomWidth: "2px",
        borderLeftWidth: "2px",
        borderTopStyle: "solid",
        borderRightStyle: "solid",
        borderBottomStyle: "solid",
        borderLeftStyle: "solid",
        borderTopColor: tokens.colorNeutralStroke1,
        borderRightColor: tokens.colorNeutralStroke1,
        borderBottomColor: tokens.colorNeutralStroke1,
        borderLeftColor: tokens.colorNeutralStroke1,
        backgroundColor: tokens.colorNeutralBackground1,
        borderRadius: tokens.borderRadiusMedium,
        userSelect: "none",
        transition: "border-color 0.1s ease, background-color 0.1s ease",
        boxShadow: "none",
        ":hover": {
            borderTopColor: tokens.colorBrandStroke1,
            borderRightColor: tokens.colorBrandStroke1,
            borderBottomColor: tokens.colorBrandStroke1,
            borderLeftColor: tokens.colorBrandStroke1,
            backgroundColor: tokens.colorNeutralBackground1Hover,
        },
    },
    cardSelected: {
        borderTopColor: tokens.colorBrandStroke1,
        borderRightColor: tokens.colorBrandStroke1,
        borderBottomColor: tokens.colorBrandStroke1,
        borderLeftColor: tokens.colorBrandStroke1,
        backgroundColor: tokens.colorBrandBackground2,
        ":hover": {
            borderTopColor: tokens.colorBrandStroke1,
            borderRightColor: tokens.colorBrandStroke1,
            borderBottomColor: tokens.colorBrandStroke1,
            borderLeftColor: tokens.colorBrandStroke1,
            backgroundColor: tokens.colorBrandBackground2Hover,
        },
    },
    cardTopRow: {
        display: "flex",
        alignItems: "flex-start",
        justifyContent: "space-between",
        gap: tokens.spacingHorizontalS,
    },
    cardIcon: {
        color: tokens.colorBrandForeground1,
        flexShrink: 0,
        display: "flex",
        alignItems: "center",
    },
    cardIconNeutral: {
        color: tokens.colorNeutralForeground3,
    },
    checkboxIcon: {
        color: tokens.colorBrandForeground1,
        fontSize: "20px",
        flexShrink: 0,
        display: "flex",
        alignItems: "center",
    },
    checkboxIconNeutral: {
        color: tokens.colorNeutralForeground3,
    },
    cardLabel: {
        color: tokens.colorNeutralForeground1,
        marginTop: tokens.spacingVerticalXS,
    },
    cardDescription: {
        color: tokens.colorNeutralForeground2,
    },
    skipMessage: {
        color: tokens.colorNeutralForeground3,
        textAlign: "center",
        paddingTop: tokens.spacingVerticalS,
    },
    dynamicStepRoot: {
        display: "flex",
        flexDirection: "column",
        gap: tokens.spacingVerticalL,
        paddingTop: tokens.spacingVerticalM,
        paddingBottom: tokens.spacingVerticalM,
        paddingLeft: tokens.spacingHorizontalXL,
        paddingRight: tokens.spacingHorizontalXL,
    },
    loadingCenter: {
        display: "flex",
        alignItems: "center",
        justifyContent: "center",
        paddingTop: tokens.spacingVerticalXXL,
        paddingBottom: tokens.spacingVerticalXXL,
    },
    successRow: {
        display: "flex",
        alignItems: "center",
        gap: tokens.spacingHorizontalS,
    },
    sectionHeader: {
        fontWeight: tokens.fontWeightSemibold as unknown as string,
        color: tokens.colorNeutralForeground1,
    },
    sectionExplanation: {
        color: tokens.colorNeutralForeground3,
        marginBottom: tokens.spacingVerticalXS,
    },
    sectionBlock: {
        display: "flex",
        flexDirection: "column",
        gap: tokens.spacingVerticalXS,
    },
    successBlock: {
        display: "flex",
        flexDirection: "column",
        gap: tokens.spacingVerticalS,
        backgroundColor: tokens.colorNeutralBackground1,
        borderRadius: tokens.borderRadiusMedium,
        padding: tokens.spacingVerticalM,
        border: `1px solid ${tokens.colorPaletteGreenBorder1}`,
    },
    indexingRow: {
        display: "flex",
        alignItems: "center",
        gap: tokens.spacingHorizontalS,
        color: tokens.colorNeutralForeground3,
    },
});

// ---------------------------------------------------------------------------
// CheckboxCard sub-component
// ---------------------------------------------------------------------------

interface ICheckboxCardProps {
    def: INextStepCardDef;
    selected: boolean;
    onToggle: (id: NextStepActionId) => void;
}

const CheckboxCard: React.FC<ICheckboxCardProps> = ({ def, selected, onToggle }) => {
    const styles = useStyles();

    const handleClick = React.useCallback(() => {
        onToggle(def.id);
    }, [def.id, onToggle]);

    const handleKeyDown = React.useCallback(
        (e: React.KeyboardEvent) => {
            if (e.key === " " || e.key === "Enter") {
                e.preventDefault();
                onToggle(def.id);
            }
        },
        [def.id, onToggle]
    );

    return (
        <Card
            className={mergeClasses(styles.card, selected && styles.cardSelected)}
            onClick={handleClick}
            onKeyDown={handleKeyDown}
            role="checkbox"
            aria-checked={selected}
            tabIndex={0}
            aria-label={`${def.label}: ${def.description}${selected ? " — selected" : ""}`}
        >
            <div className={styles.cardTopRow}>
                <span
                    className={mergeClasses(
                        styles.cardIcon,
                        !selected && styles.cardIconNeutral
                    )}
                    aria-hidden="true"
                >
                    {def.icon}
                </span>
                <span
                    className={mergeClasses(
                        styles.checkboxIcon,
                        !selected && styles.checkboxIconNeutral
                    )}
                    aria-hidden="true"
                >
                    {selected ? (
                        <CheckboxCheckedRegular fontSize={22} />
                    ) : (
                        <CheckboxUncheckedRegular fontSize={22} />
                    )}
                </span>
            </div>
            <Text size={300} weight="semibold" className={styles.cardLabel}>
                {def.label}
            </Text>
            <Text size={200} className={styles.cardDescription}>
                {def.description}
            </Text>
        </Card>
    );
};

// ---------------------------------------------------------------------------
// WorkOnAnalysisStepContent — inline playbook selection + analysis creation
// ---------------------------------------------------------------------------

interface IWorkOnAnalysisStepContentProps {
    /** Successfully uploaded file results for document picker. */
    successfulFiles: OrchestratorFileResult[];
    // `containerId: string` was DELETED 2026-09-03 (task 076). It was declared, threaded through
    // three components, destructured here — and NEVER READ by this component's body. Removed with
    // the rest of the wizard's container plumbing rather than left as an unread prop.
    /** BFF API base URL. */
    bffBaseUrl: string;
    /** Called when analysis is created (signals canAdvance=true). */
    onAnalysisCreated: () => void;
}

const WorkOnAnalysisStepContent: React.FC<IWorkOnAnalysisStepContentProps> = ({
    successfulFiles,
    bffBaseUrl,
    onAnalysisCreated,
}) => {
    const styles = useStyles();
    // Shared cross-frame walker (task 081 / C-8).
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    const webApi: any = React.useMemo(() => {
        const api = getXrm((x: any) => typeof x.WebApi?.retrieveMultipleRecords === 'function')?.WebApi;
        return api?.retrieveMultipleRecords ? api : undefined;
    }, []);

    // Data state
    const [isLoading, setIsLoading] = React.useState(true);
    const [error, setError] = React.useState<string | null>(null);
    const [playbooks, setPlaybooks] = React.useState<IPlaybook[]>([]);

    // Selection state
    const [selectedPlaybook, setSelectedPlaybook] = React.useState<IPlaybook | null>(null);
    const [playbookScopes, setPlaybookScopes] = React.useState<IPlaybookScopes | null>(null);
    const [selectedDocumentId, setSelectedDocumentId] = React.useState<string | null>(
        successfulFiles.length === 1 ? (successfulFiles[0].createResult?.documentId ?? null) : null
    );

    // Execution state
    const [isCreating, setIsCreating] = React.useState(false);
    const [analysisUrl, setAnalysisUrl] = React.useState<string | null>(null);

    // Load playbooks on mount
    React.useEffect(() => {
        if (!webApi) {
            setError("Dataverse WebAPI not available.");
            setIsLoading(false);
            return;
        }
        let cancelled = false;
        (async () => {
            try {
                const data = await loadAllData(webApi);
                if (cancelled) return;
                setPlaybooks(data.playbooks);
            } catch (err) {
                if (cancelled) return;
                setError(err instanceof Error ? err.message : "Failed to load playbooks");
            } finally {
                if (!cancelled) setIsLoading(false);
            }
        })();
        return () => { cancelled = true; };
    }, [webApi]);

    // Playbook selection handler
    const handlePlaybookSelect = React.useCallback(async (playbook: IPlaybook) => {
        setSelectedPlaybook(playbook);
        setPlaybookScopes(null);
        try {
            const scopes = await loadPlaybookScopes(webApi, playbook.id);
            setPlaybookScopes(scopes);
        } catch (err) {
            console.error("[WorkOnAnalysis] Failed to load playbook scopes:", err);
        }
    }, [webApi]);

    // Create analysis handler
    const handleCreateAnalysis = React.useCallback(async () => {
        if (!selectedPlaybook || !playbookScopes || !selectedDocumentId) return;
        setIsCreating(true);
        setError(null);
        try {
            const analysisId = await createAndAssociate(spaarkeAuthenticatedFetch, bffBaseUrl, {
                documentId: selectedDocumentId,
                documentName: successfulFiles.find(
                    (f) => f.createResult?.documentId === selectedDocumentId
                )?.fileName ?? "Document",
                playbookId: selectedPlaybook.id,
                actionId: playbookScopes.actionIds[0] ?? "",
                skillIds: playbookScopes.skillIds,
                knowledgeIds: playbookScopes.knowledgeIds,
                toolIds: playbookScopes.toolIds,
            });

            // Build analysis URL (don't auto-navigate — let user choose)
            const clientUrl = getClientUrl();
            if (clientUrl) {
                const url = `${clientUrl}/main.aspx?etn=sprk_analysis&id=${analysisId}&pagetype=entityrecord`;
                setAnalysisUrl(url);
            }
            onAnalysisCreated();
        } catch (err) {
            setError(err instanceof Error ? err.message : "Failed to create analysis");
        } finally {
            setIsCreating(false);
        }
    }, [selectedPlaybook, playbookScopes, selectedDocumentId, successfulFiles, bffBaseUrl]);

    const canCreate = selectedPlaybook !== null && playbookScopes !== null && selectedDocumentId !== null;

    if (isLoading) {
        return (
            <div className={styles.loadingCenter}>
                <Spinner size="medium" label="Loading playbooks..." />
            </div>
        );
    }

    return (
        <div className={styles.dynamicStepRoot}>
            <Text as="h2" size={500} weight="semibold">Work on Analysis</Text>
            <Text size={300} style={{ color: tokens.colorNeutralForeground3 }}>
                Create an AI-powered analysis on your uploaded document.
            </Text>

            {error && (
                <MessageBar intent="error">
                    <MessageBarBody>{error}</MessageBarBody>
                </MessageBar>
            )}

            {/* ── Choose a file ────────────────────────────────── */}
            <div className={styles.sectionBlock}>
                <Text size={300} className={styles.sectionHeader}>Choose a file:</Text>
                <Text size={200} className={styles.sectionExplanation}>
                    Select the document you want to analyze.
                </Text>
                {successfulFiles.length > 1 && (
                    <DocumentPicker
                        documents={successfulFiles}
                        selectedDocumentId={selectedDocumentId}
                        onSelectionChange={setSelectedDocumentId}
                    />
                )}
                {successfulFiles.length === 1 && (
                    <Text size={200} style={{ fontStyle: "italic", color: tokens.colorNeutralForeground2 }}>
                        {successfulFiles[0].fileName}
                    </Text>
                )}
            </div>

            {/* ── Choose a playbook ──────────────────────────── */}
            <div className={styles.sectionBlock}>
                <Text size={300} className={styles.sectionHeader}>Choose a playbook:</Text>
                <Text size={200} className={styles.sectionExplanation}>
                    Select an AI playbook to define the analysis scope.
                </Text>
                <PlaybookCardGrid
                    playbooks={playbooks}
                    selectedId={selectedPlaybook?.id}
                    onSelect={handlePlaybookSelect}
                    isLoading={false}
                    compact={true}
                />
                {/* Create button — right-aligned under playbook grid */}
                <div style={{ display: "flex", justifyContent: "flex-end", marginTop: tokens.spacingVerticalS }}>
                    <Button
                        appearance="primary"
                        icon={<BrainCircuitRegular />}
                        onClick={handleCreateAnalysis}
                        disabled={!canCreate || isCreating}
                    >
                        {isCreating ? "Creating Analysis..." : "Create Analysis"}
                    </Button>
                </div>
            </div>

            {/* ── Success confirmation ────────────────────────── */}
            {analysisUrl && (
                <div className={styles.successBlock}>
                    <div className={styles.successRow}>
                        <CheckmarkCircleRegular
                            style={{ color: tokens.colorPaletteGreenForeground1, fontSize: "24px" }}
                        />
                        <Text size={400} weight="semibold">Analysis created successfully!</Text>
                    </div>
                    <Text size={300} style={{ color: tokens.colorNeutralForeground2 }}>
                        Your analysis is ready. Click below to open it in a new tab.
                    </Text>
                    <Link
                        href={analysisUrl}
                        target="_blank"
                        rel="noopener noreferrer"
                        style={{ fontSize: tokens.fontSizeBase300 }}
                    >
                        Open Analysis
                    </Link>
                </div>
            )}
        </div>
    );
};

// ---------------------------------------------------------------------------
// FindSimilarStepContent — inline dialog + ensure-indexed
// ---------------------------------------------------------------------------

interface IFindSimilarStepContentProps {
    successfulFiles: OrchestratorFileResult[];
    // `containerId: string` was DELETED 2026-09-03 (task 076). It carried the container the WIZARD
    // resolved when it opened — one value for the whole session — onto a viewer URL that is about
    // ONE document. The per-document drive the server actually wrote to is already on
    // `createResult.driveId`, so the viewer now gets that instead: a fact rather than a guess, and
    // correct even when two selected documents live in different containers.
    /** Map of local file ID -> uploaded document info (for driveId/itemId). */
    uploadedDocumentMap?: Map<string, UploadedDocumentInfo>;
    /** BFF API base URL for indexing trigger. */
    bffBaseUrl: string;
    /** Token provider for BFF API authentication. */
    bffTokenProvider: () => Promise<string>;
    /** The parent the upload was given (#3299). */
    parentContext: ParentContext;
}

const FindSimilarStepContent: React.FC<IFindSimilarStepContentProps> = ({
    successfulFiles,
    uploadedDocumentMap,
    bffBaseUrl,
    bffTokenProvider,
    parentContext,
}) => {
    const styles = useStyles();

    const [selectedDocumentId, setSelectedDocumentId] = React.useState<string | null>(
        successfulFiles.length === 1 ? (successfulFiles[0].createResult?.documentId ?? null) : null
    );
    const [showViewer, setShowViewer] = React.useState(false);
    const [isIndexing, setIsIndexing] = React.useState(false);
    const [tenantId, setTenantId] = React.useState<string>("");
    const [indexWarning, setIndexWarning] = React.useState<string | null>(null);
    // Documents already sent for indexing from this step: the server queued indexing at upload too, so one explicit request each is enough.
    const indexAttemptedRef = React.useRef(new Set<string>());

    // Resolve tenantId asynchronously from MSAL account on mount
    React.useEffect(() => {
        let cancelled = false;
        (async () => {
            try {
                const tid = await getAuthProvider().getTenantId();
                if (!cancelled && tid) setTenantId(tid);
            } catch {
                // Non-critical — viewer will show error about missing tenantId
            }
        })();
        return () => { cancelled = true; };
    }, []);

    // Build the DocumentRelationshipViewer URL
    const viewerUrl = React.useMemo(() => {
        if (!selectedDocumentId || !tenantId) return null;
        const clientUrl = getClientUrl();
        if (!clientUrl) return null;
        // The SELECTED document's own drive, as reported by the server on upload — not a
        // session-wide container the client guessed. Omitted when absent rather than back-filled
        // from anything else: the viewer resolves it from the document record in that case, which
        // is strictly better than being handed the wrong one.
        const documentDriveId = successfulFiles.find(
            (f) => f.createResult?.documentId === selectedDocumentId,
        )?.createResult?.driveId;
        const params = new URLSearchParams();
        params.set("documentId", selectedDocumentId);
        params.set("tenantId", tenantId);
        if (documentDriveId) params.set("containerId", documentDriveId);
        return `${clientUrl}/WebResources/sprk_documentrelationshipviewer?data=${encodeURIComponent(params.toString())}`;
    }, [selectedDocumentId, successfulFiles, tenantId]);

    // Ensure file is indexed, then open dialog
    const handleOpenFindSimilar = React.useCallback(async () => {
        if (!selectedDocumentId) return;

        // Find the file's driveId/itemId from uploadedDocumentMap
        const fileResult = successfulFiles.find(
            (f) => f.createResult?.documentId === selectedDocumentId
        );
        const driveId = fileResult?.createResult?.driveId;
        const itemId = fileResult?.createResult?.itemId;

        // Trigger indexing once per document in this wizard session, if we have file metadata. The request is the
        // upload's own body (tenant, document, parent; #3299). A refusal is shown INSTEAD of opening the viewer, which
        // is a modal that would hide it; the next click opens the viewer (the upload's own indexing may have run).
        setIndexWarning(null);
        if (driveId && itemId && !indexAttemptedRef.current.has(selectedDocumentId)) {
            indexAttemptedRef.current.add(selectedDocumentId);
            setIsIndexing(true);
            try {
                const indexed = await requestFindSimilarIndexing(
                    spaarkeAuthenticatedFetch,
                    bffBaseUrl,
                    {
                        documentId: selectedDocumentId,
                        driveId,
                        itemId,
                        fileName: fileResult?.fileName ?? "document",
                        parentContext,
                    },
                    async () => tenantId || (await getAuthProvider().getTenantId()),
                );
                if (!indexed) {
                    setIndexWarning(
                        "This document could not be sent for indexing, so similar-document results may not include it yet. " +
                            "Select Find Similar Documents again to see the results anyway.",
                    );
                    return;
                }
            } finally {
                setIsIndexing(false);
            }
        }

        setShowViewer(true);
    }, [selectedDocumentId, successfulFiles, bffBaseUrl, tenantId, parentContext]);

    return (
        <div className={styles.dynamicStepRoot}>
            <Text as="h2" size={500} weight="semibold">Find Similar</Text>
            <Text size={300} style={{ color: tokens.colorNeutralForeground3 }}>
                Search for similar documents across the tenant using AI-powered semantic search.
            </Text>

            {/* ── Choose a file ────────────────────────────────── */}
            <div className={styles.sectionBlock}>
                <Text size={300} className={styles.sectionHeader}>Choose a file:</Text>
                <Text size={200} className={styles.sectionExplanation}>
                    Select the document to find similar documents for.
                </Text>
                {successfulFiles.length > 1 && (
                    <DocumentPicker
                        documents={successfulFiles}
                        selectedDocumentId={selectedDocumentId}
                        onSelectionChange={setSelectedDocumentId}
                    />
                )}
                {successfulFiles.length === 1 && (
                    <Text size={200} style={{ fontStyle: "italic", color: tokens.colorNeutralForeground2 }}>
                        {successfulFiles[0].fileName}
                    </Text>
                )}
            </div>

            {isIndexing ? (
                <div className={styles.indexingRow}>
                    <Spinner size="tiny" />
                    <Text size={200}>Ensuring document is indexed for semantic search...</Text>
                </div>
            ) : (
                <div>
                    <Button
                        appearance="primary"
                        icon={<DocumentSearchRegular />}
                        onClick={handleOpenFindSimilar}
                        disabled={!selectedDocumentId}
                    >
                        Find Similar Documents
                    </Button>
                </div>
            )}

            {indexWarning && (
                <MessageBar intent="warning">
                    <MessageBarBody>{indexWarning}</MessageBarBody>
                </MessageBar>
            )}

            {/* Inline Find Similar viewer overlay (#714 rename: FindSimilarDialog → FindSimilarViewerDialog) */}
            <FindSimilarViewerDialog
                open={showViewer}
                onClose={() => setShowViewer(false)}
                url={viewerUrl}
            />
        </div>
    );
};

// ---------------------------------------------------------------------------
// buildDynamicStepConfig
// ---------------------------------------------------------------------------

interface IDynamicStepBuildOptions {
    emailStepProps: IDocumentEmailStepProps;
    /** Uploaded documents shaped for the EmailComposer's `wizardContext` (attachments). */
    wizardUploadedFiles?: IWizardContext["uploadedFiles"];
    /** Registers the Send-Email composer controller (Finish guard). */
    onEmailControllerChange?: (controller: IDocumentEmailComposeController | null) => void;
    successfulFiles?: OrchestratorFileResult[];
    // `containerId` DELETED 2026-09-03 (task 076) — see the two step-content prop blocks above.
    uploadedDocumentMap?: Map<string, UploadedDocumentInfo>;
    bffBaseUrl: string;
    bffTokenProvider: () => Promise<string>;
    /** The parent the upload was given (#3299). */
    parentContext: ParentContext;
    /** Ref that tracks whether analysis has been created (for canAdvance). */
    analysisCreatedRef: React.MutableRefObject<boolean>;
    /** Ref to WizardShell handle — used to call requestUpdate() after analysis creation. */
    wizardShellRef: React.RefObject<IWizardShellHandle | null>;
}

function buildDynamicStepConfig(
    actionId: NextStepActionId,
    options: IDynamicStepBuildOptions
): IWizardStepConfig {
    const stepId = DYNAMIC_STEP_ID_MAP[actionId];
    const stepLabel = DYNAMIC_STEP_LABEL_MAP[actionId];

    if (actionId === "send-email") {
        return {
            id: stepId,
            label: stepLabel,
            canAdvance: () => true,
            isSkippable: true,
            renderContent: () => (
                <DocumentEmailStep
                    {...options.emailStepProps}
                    uploadedFiles={options.wizardUploadedFiles}
                    authenticatedFetch={spaarkeAuthenticatedFetch}
                    bffBaseUrl={options.bffBaseUrl}
                    onControllerChange={options.onEmailControllerChange}
                />
            ),
        };
    }

    if (actionId === "work-on-analysis") {
        return {
            id: stepId,
            label: stepLabel,
            canAdvance: () => options.analysisCreatedRef.current,
            isSkippable: true,
            renderContent: () => (
                <WorkOnAnalysisStepContent
                    successfulFiles={options.successfulFiles ?? []}
                    bffBaseUrl={options.bffBaseUrl}
                    onAnalysisCreated={() => {
                        options.analysisCreatedRef.current = true;
                        options.wizardShellRef.current?.requestUpdate();
                    }}
                />
            ),
        };
    }

    // find-similar
    return {
        id: stepId,
        label: stepLabel,
        canAdvance: () => true,
        isSkippable: true,
        renderContent: () => (
            <FindSimilarStepContent
                successfulFiles={options.successfulFiles ?? []}
                uploadedDocumentMap={options.uploadedDocumentMap}
                bffBaseUrl={options.bffBaseUrl}
                bffTokenProvider={options.bffTokenProvider}
                parentContext={options.parentContext}
            />
        ),
    };
}

// ---------------------------------------------------------------------------
// NextStepsStep (exported)
// ---------------------------------------------------------------------------

export const NextStepsStep: React.FC<INextStepsStepProps> = ({
    selectedNextSteps,
    onNextStepsChanged,
    wizardShellRef,
    emailStepProps,
    uploadedDocumentMap,
    uploadedFiles,
    bffBaseUrl,
    bffTokenProvider,
    parentContext,
    onEmailControllerChange,
}) => {
    const styles = useStyles();

    // Track previous selection to diff adds/removes for dynamic steps
    const prevSelectedRef = React.useRef<NextStepActionId[]>([]);

    // Ref that tracks whether analysis has been created (for canAdvance)
    const analysisCreatedRef = React.useRef(false);

    const handleToggle = React.useCallback(
        (id: NextStepActionId) => {
            let next: NextStepActionId[];
            if (selectedNextSteps.includes(id)) {
                next = selectedNextSteps.filter((a) => a !== id);
            } else {
                const orderedIds = CARD_DEFS.map((d) => d.id);
                next = orderedIds.filter(
                    (orderedId) => selectedNextSteps.includes(orderedId) || orderedId === id
                );
            }
            onNextStepsChanged(next);
        },
        [selectedNextSteps, onNextStepsChanged]
    );

    // Build successful files list for document picker in dynamic steps
    const successfulFiles = React.useMemo((): OrchestratorFileResult[] => {
        if (!uploadedDocumentMap || !uploadedFiles) return [];
        return uploadedFiles
            .filter((f) => uploadedDocumentMap.has(f.id))
            .map((f) => {
                const info = uploadedDocumentMap.get(f.id)!;
                return {
                    fileName: f.name,
                    success: true,
                    createResult: {
                        success: true,
                        fileName: f.name,
                        recordId: info.documentId,
                        documentId: info.documentId,
                        driveId: info.driveId,
                        itemId: info.itemId,
                    },
                };
            });
    }, [uploadedDocumentMap, uploadedFiles]);

    // Uploaded documents shaped for the EmailComposer's `wizardContext` (attachments on Send Email).
    const wizardUploadedFiles = React.useMemo((): IWizardContext["uploadedFiles"] => {
        if (!uploadedDocumentMap || !uploadedFiles) return [];
        return uploadedFiles
            .filter((f) => uploadedDocumentMap.has(f.id))
            .map((f) => {
                const info = uploadedDocumentMap.get(f.id)!;
                return {
                    documentId: info.documentId,
                    driveItemId: info.itemId,
                    fileName: f.name,
                    mimeType: f.file?.type || "application/octet-stream",
                    sizeBytes: f.sizeBytes ?? 0,
                };
            });
    }, [uploadedDocumentMap, uploadedFiles]);

    // Sync dynamic steps with selected actions
    React.useEffect(() => {
        const prev = prevSelectedRef.current;
        const next = selectedNextSteps;

        for (const actionId of next) {
            if (!prev.includes(actionId)) {
                wizardShellRef.current?.addDynamicStep(
                    buildDynamicStepConfig(actionId, {
                        emailStepProps,
                        wizardUploadedFiles,
                        onEmailControllerChange,
                        successfulFiles,
                        uploadedDocumentMap,
                        bffBaseUrl,
                        bffTokenProvider,
                        parentContext,
                        analysisCreatedRef,
                        wizardShellRef,
                    }),
                    DYNAMIC_CANONICAL_ORDER
                );
            }
        }

        for (const actionId of prev) {
            if (!next.includes(actionId)) {
                wizardShellRef.current?.removeDynamicStep(DYNAMIC_STEP_ID_MAP[actionId]);
            }
        }

        prevSelectedRef.current = next;
    }, [selectedNextSteps, wizardShellRef, emailStepProps, wizardUploadedFiles, onEmailControllerChange, successfulFiles, uploadedDocumentMap, bffBaseUrl, bffTokenProvider, parentContext]);

    return (
        <div className={styles.root}>
            <div className={styles.headerText}>
                <Text as="h2" size={500} weight="semibold" className={styles.stepTitle}>
                    Next steps
                </Text>
                <Text size={200} className={styles.stepSubtitle}>
                    Optionally select follow-on actions to perform after uploading your
                    files. You can skip all and handle these later.
                </Text>
            </div>

            <div className={styles.cardRow} role="group" aria-label="Follow-on actions">
                {CARD_DEFS.map((def) => (
                    <CheckboxCard
                        key={def.id}
                        def={def}
                        selected={selectedNextSteps.includes(def.id)}
                        onToggle={handleToggle}
                    />
                ))}
            </div>

            {selectedNextSteps.length === 0 && (
                <Text size={200} className={styles.skipMessage}>
                    No actions selected — click Finish to complete the upload without
                    follow-on steps.
                </Text>
            )}
        </div>
    );
};
