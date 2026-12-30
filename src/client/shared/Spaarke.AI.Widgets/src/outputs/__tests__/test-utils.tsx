/**
 * Shared test utilities for Spaarke AI output and source widget tests.
 *
 * Provides:
 *   - renderWithTheme: wraps render() in FluentProvider with a given theme.
 *   - fastestMountMs: how long a widget takes to mount, without the pauses of a busy machine.
 *   - Mock prop factories for each of the 11 output widgets and 6 source widgets.
 *
 * Task: AIPU-051 — Dark Mode and NFR Verification
 * Constraint: No production widget source files are modified here.
 */

import React from 'react';
import { render, type RenderResult } from '@testing-library/react';
import { FluentProvider, webLightTheme, webDarkTheme } from '@fluentui/react-components';

// Re-export themes so test files import from one place
export { webLightTheme, webDarkTheme };

// ---------------------------------------------------------------------------
// renderWithTheme helper
// ---------------------------------------------------------------------------

/**
 * Renders the given element wrapped in a FluentProvider with the specified
 * theme. Defaults to webLightTheme.
 */
export function renderWithTheme(
  ui: React.ReactElement,
  theme: typeof webLightTheme | typeof webDarkTheme = webLightTheme
): RenderResult {
  return render(<FluentProvider theme={theme}>{ui}</FluentProvider>);
}

/**
 * The time of the fastest of several mounts, for the NFR-01 limit. Every sample contains the widget's whole render cost, so a widget
 * over the limit is over it in all of them. A garbage collection or a busy CI runner only adds time to some: one timed mount measured
 * that too (#1906: 231 ms for a widget that mounts in about 5 ms).
 */
export function fastestMountMs(
  ui: React.ReactElement,
  theme: typeof webLightTheme | typeof webDarkTheme,
  mounts = 5
): number {
  let fastest = Infinity;
  for (let i = 0; i < mounts; i++) {
    const start = performance.now();
    const { unmount } = renderWithTheme(ui, theme);
    fastest = Math.min(fastest, performance.now() - start);
    unmount();
  }
  return fastest;
}

// ---------------------------------------------------------------------------
// Output widget mock prop factories
// ---------------------------------------------------------------------------

/** Minimal valid props for BudgetDashboardWidget */
export function mockBudgetDashboardProps() {
  return {
    data: {
      title: 'Q3 Matter Budget',
      items: [
        { label: 'Legal Fees', spent: 50000, budget: 80000, currency: 'USD' },
        { label: 'Disbursements', spent: 12000, budget: 10000, currency: 'USD' },
      ],
    },
    isLoading: false,
  };
}

/** Minimal valid props for SearchResultsWidget */
export function mockSearchResultsProps() {
  return {
    data: {
      query: 'force majeure clause',
      results: [
        {
          id: 'r1',
          title: 'Contract Analysis 2024',
          excerpt: 'The force majeure clause is triggered by...',
          score: 0.92,
          url: 'https://example.com/doc1',
        },
      ],
    },
    isLoading: false,
  };
}

/** Minimal valid props for AnalysisEditorWidget */
export function mockAnalysisEditorProps() {
  return {
    data: {
      sections: [
        {
          heading: 'Executive Summary',
          body: 'This agreement outlines the obligations of both parties.',
        },
        {
          heading: 'Key Risks',
          body: 'The indemnification clause is broader than standard.',
        },
      ],
      editable: false,
    },
    isLoading: false,
  };
}

/** Minimal valid props for ContractComparisonWidget */
export function mockContractComparisonProps() {
  return {
    data: {
      leftLabel: 'Original',
      rightLabel: 'Revised',
      clauses: [
        {
          id: 'clause-1',
          left: 'Termination requires 30-day notice.',
          right: 'Termination requires 60-day notice.',
          hasDelta: true,
        },
        {
          id: 'clause-2',
          left: 'Governing law: New York.',
          right: 'Governing law: New York.',
          hasDelta: false,
        },
      ],
    },
    isLoading: false,
  };
}

// (Timeline / DocumentCompare / Chart / DataTable mock factories removed in
// Track-B batch 3, ai-architecture-redesign-r1 — the widgets were deleted.)

/** Minimal valid props for StatusSummaryWidget */
export function mockStatusSummaryProps() {
  return {
    data: {
      title: 'Contract Health',
      categories: [
        {
          id: 'cat-1',
          label: 'Compliance',
          status: 'success' as const,
          summary: 'All required clauses present.',
        },
        {
          id: 'cat-2',
          label: 'Risk',
          status: 'warning' as const,
          summary: 'Broad indemnification clause.',
        },
      ],
    },
    isLoading: false,
  };
}

/** Minimal valid props for RecommendationWidget */
export function mockRecommendationProps() {
  return {
    data: {
      recommendations: [
        {
          id: 'rec-1',
          priority: 'high' as const,
          text: 'Narrow the indemnification scope.',
          rationale: 'Current language creates unlimited liability.',
        },
        {
          id: 'rec-2',
          priority: 'medium' as const,
          text: 'Add a dispute resolution clause.',
        },
      ],
    },
    isLoading: false,
  };
}

/** Minimal valid props for ActionPlanWidget */
export function mockActionPlanProps() {
  return {
    data: {
      title: 'Action Plan',
      steps: [
        { id: 'step-1', label: 'Review redlines', completed: false },
        { id: 'step-2', label: 'Send to client', completed: false },
      ],
    },
    isLoading: false,
  };
}

// ---------------------------------------------------------------------------
// Source widget mock prop factories
// ---------------------------------------------------------------------------

/** Minimal valid props for DocumentViewerWidget */
export function mockDocumentViewerProps() {
  return {
    data: {
      documentUrl: 'https://example.com/doc.pdf',
      fileName: 'Agreement.pdf',
      mimeType: 'application/pdf',
      canDownload: false,
    },
    isLoading: false,
  };
}

/** Minimal valid props for WebSourceWidget */
export function mockWebSourceProps() {
  return {
    data: {
      url: 'https://example.com',
      title: 'Example Web Source',
    },
    isLoading: false,
  };
}

/** Minimal valid props for LegalLibraryWidget */
export function mockLegalLibraryProps() {
  return {
    data: {
      citation: 'Brown v. Board of Education, 347 U.S. 483 (1954)',
      court: 'U.S. Supreme Court',
      date: 'May 17, 1954',
      excerpt: 'We conclude that in the field of public education the doctrine of separate but equal has no place.',
      url: 'https://example.com/brown-v-board',
    },
    isLoading: false,
  };
}

/** Minimal valid props for CitationWidget */
export function mockCitationProps() {
  return {
    data: {
      citations: [
        {
          id: 'cit-1',
          index: 1,
          text: 'Smith v. Jones, 123 F.3d 456 (9th Cir. 2000)',
          sourceType: 'legal' as const,
          url: 'https://example.com/smith-v-jones',
        },
        {
          id: 'cit-2',
          index: 2,
          text: 'Contract Law Principles, 4th Ed.',
          sourceType: 'document' as const,
        },
      ],
    },
    isLoading: false,
  };
}

/** Minimal valid props for ImageViewerWidget */
export function mockImageViewerProps() {
  return {
    data: {
      src: 'https://example.com/image.png',
      alt: 'Contract diagram',
      caption: 'Figure 1: Agreement structure',
    },
    isLoading: false,
  };
}

/** Minimal valid props for CodeViewerWidget */
export function mockCodeViewerProps() {
  return {
    data: {
      code: 'const x = 1;\nconsole.log(x);\n',
      language: 'typescript',
      showLineNumbers: true,
    },
    isLoading: false,
  };
}
