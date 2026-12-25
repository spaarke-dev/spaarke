/**
 * Shared builders for the Procedures page's logic tests (ebilling-r1 task 196; RuleReview `__tests__/testKit.ts` shape).
 */

import { ApiError, AuthError } from '@spaarke/auth';
import type { ApiResult, ProcedurePermissions, ProcedureVersionView, ProcedureView, RuleSetRead, VersionPermissionFlag } from '../services/procedureApi';
import { toFailure } from '../services/procedureApi';

export const PROC_ID = '11111111-1111-1111-1111-111111111111';
export const V1 = '22222222-2222-2222-2222-222222222221';
export const V2 = '22222222-2222-2222-2222-222222222222';
export const RULESET_ID = '33333333-3333-3333-3333-333333333333';
export const FILE_ID = '44444444-4444-4444-4444-444444444444';

export function version(overrides: Partial<ProcedureVersionView> = {}): ProcedureVersionView {
  return {
    id: V1,
    versionNumber: 1,
    status: 'Draft',
    effectiveFrom: '2026-01-01',
    effectiveTo: null,
    previousVersionId: null,
    fileId: FILE_ID,
    fileName: 'guidelines.pdf',
    ...VERSION_PERMITTED,
    ...overrides,
  };
}

/** Every write permitted: the state tests start from these and the permission tests take flags away. */
export const ALL_PERMITTED: Required<ProcedurePermissions> = {
  canEdit: true, canAddVersion: true, canChangeVersion: true, canPublish: true, canRetireVersion: true, canRetire: true,
  canImportRateCards: true, canManageRateCards: true,
};
export const VERSION_PERMITTED: Required<Pick<ProcedureVersionView, VersionPermissionFlag>> = { canUploadFile: true, canDraft: true };

export function view(versions: ProcedureVersionView[] = [version()], overrides: Partial<ProcedureView> = {}): ProcedureView {
  return {
    id: PROC_ID,
    name: 'Acme billing guidelines',
    firmFacingName: null,
    type: 'Guideline',
    appliesTo: 'AllRecords',
    firmId: null,
    issuedById: null,
    externalContactId: null,
    internalContactId: null,
    status: 'Active',
    notes: null,
    ruleSetId: RULESET_ID,
    versions,
    permissions: { ...ALL_PERMITTED },
    ...overrides,
  };
}

export function ruleSetRead(notConverted: RuleSetRead['notConverted']): RuleSetRead {
  return { ruleSet: { id: RULESET_ID, status: 'Draft' }, notConverted, proposals: [] };
}

export const ok = <T>(value: T): ApiResult<T> => ({ ok: true, value });

export function problem(status: number, errorCode: string | null, extra: Record<string, unknown> = {}): ApiError {
  return new ApiError(`HTTP ${status}`, status, { status, title: 'x', errorCode, ...extra } as never);
}

/** A failed ApiResult as the client returns it for `problem(...)`. */
export const failed = <T>(status: number, errorCode: string | null, extra: Record<string, unknown> = {}): ApiResult<T> => ({
  ok: false,
  failure: toFailure(problem(status, errorCode, extra)),
});

/** A network failure (no response). */
export const offline = <T>(): ApiResult<T> => ({ ok: false, failure: toFailure(new TypeError('Failed to fetch')) });

export { ApiError, AuthError };
