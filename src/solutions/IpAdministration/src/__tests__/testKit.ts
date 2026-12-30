/**
 * Shared builders for the IP Administration page's tests (spaarke-ip-module-r1 task 044).
 */

import { ApiError, AuthError } from '@spaarke/auth';
import type { FilingTypeChange, IpAdminApi, NumberingSetting, RenumberResult, UnfinishedList } from '../services/ipAdminApi';
import type { FilingTypeRow, IpAdminReads, RecordHit } from '../services/ipAdminReads';
import type { ApiFailure, ApiResult } from '../../../_ebilling-shared/apiFailure';

export const BASE = 'https://bff.example.com/';
export const ID_CON = '11111111-1111-4111-8111-111111111111';
export const ID_PRV = '22222222-2222-4222-8222-222222222222';
export const RIGHT_ID = '33333333-3333-4333-8333-333333333333';
export const FAMILY_ID = '44444444-4444-4444-8444-444444444444';

/** An `ApiError` as `authenticatedFetch` throws it, with a ProblemDetails body. */
export function problem(status: number, errorCode: string | null, detail: string | null = null): ApiError {
  return new ApiError(`HTTP ${status}`, status, { status, title: 'x', errorCode, detail } as never);
}

export function jsonResponse(body: unknown) {
  return { json: async () => body } as never;
}

export const failure = (over: Partial<ApiFailure> = {}): ApiFailure => ({ status: 400, errorCode: null, detail: null, signInFailed: false, ...over });

export const filingTypes: FilingTypeRow[] = [
  { id: ID_CON, code: 'US-PAT-CON', name: 'Continuation', firmName: null, hidden: false, suffix: 'C', firmSuffix: null, ipType: 'Patent', offices: 'US', parentRule: 'Required' },
  { id: ID_PRV, code: 'US-PAT-PRV', name: 'Provisional', firmName: 'Our provisional', hidden: true, suffix: 'V', firmSuffix: 'PV', ipType: 'Patent', offices: 'US', parentRule: 'None' },
];

export const rightHit: RecordHit = { id: RIGHT_ID, kind: 'right', referenceNumber: 'FAM-0001-US01C', alias: 'OLD-1', title: 'A widget' };

export const numbering: NumberingSetting = { pattern: '{type}{yyyy}-{seq:4}', scope: 'firm', problem: null };

export const nothingUnfinished: UnfinishedList = { entries: [], othersExist: false, notRead: [], notComplete: false };

export const ok = <T,>(value: T): ApiResult<T> => ({ ok: true, value });
export const bad = (f: Partial<ApiFailure> = {}): ApiResult<never> => ({ ok: false, failure: failure(f) });

/** A fake admin API: every method is a jest.fn with a default success; override per test. */
export function fakeApi(over: Partial<IpAdminApi> = {}): IpAdminApi & { [K in keyof IpAdminApi]: jest.Mock } {
  return {
    getNumbering: jest.fn(async () => ok(numbering)),
    setNumbering: jest.fn(async (pattern: string, scope) => ok({ pattern, scope, problem: null } as NumberingSetting)),
    changeFilingType: jest.fn(async (_id: string, _change: FilingTypeChange) => ok(null)),
    renumber: jest.fn(async (_kind, _id: string, number: string) => ok({ referenceNumber: number, alias: 'OLD-1, FAM-0001-US01C' } as RenumberResult)),
    getUnfinished: jest.fn(async () => ok(nothingUnfinished)),
    ...over,
  } as never;
}

export function fakeReads(over: Partial<IpAdminReads> = {}): IpAdminReads & { [K in keyof IpAdminReads]: jest.Mock } {
  return {
    filingTypes: jest.fn(async () => ({ ok: true as const, value: filingTypes.map(f => ({ ...f })), complete: true })),
    findRecords: jest.fn(async () => ({ ok: true as const, value: [{ ...rightHit }], complete: true })),
    ...over,
  } as never;
}

export { ApiError, AuthError };
