/** Builders for the Agent Profile page's tests: a profile view with its four layers, and a mock `ProfileApi`. */

import { ApiError, AuthError } from '@spaarke/auth';
import type {
  ApiFailure,
  ApiResult,
  CompiledProfile,
  EditableLayer,
  FirmDiff,
  LayerView,
  ProfileApi,
  ProfilePosition,
  ProfileView,
  WriteResult,
} from '../services/profileApi';

export const MATTER_ID = '33333333-3333-3333-3333-333333333333';
export const PERSON_V1 = 'aaaaaaaa-0000-0000-0000-000000000001';
export const PERSON_V2 = 'aaaaaaaa-0000-0000-0000-000000000002';

export const pos = (topicId: string, text: string, source: string, side = 'mutual', locked = false): ProfilePosition => ({
  topicId,
  onBehalfOf: side,
  text,
  locked,
  source,
});

const emptyDiff = (over: Partial<FirmDiff> = {}): FirmDiff => ({
  positions: [],
  firmGateFloor: 'Tier2a',
  layerGateFloor: null,
  gateFloorEffect: 'not-stated',
  tools: { removedFromFirm: [], notInFirmIgnored: [] },
  modelTiers: { removedFromFirm: [], notInFirmIgnored: [] },
  firmDefaultModelTier: 'Standard',
  layerDefaultModelTier: null,
  ...over,
});

export function layer(kind: LayerView['layer'], editable: boolean, over: Partial<LayerView> = {}): LayerView {
  const firm = kind === 'firm';
  return {
    layer: kind,
    profileId: `profile-${kind}`,
    versionId: `version-${kind}`,
    versionNumber: 3,
    editable,
    body: {
      layer: kind,
      ...(firm ? { gateFloor: 'Tier2a', allowedTools: ['spaarke_review_nda'], allowedModelTiers: ['Fast', 'Standard'], defaultModelTier: 'Standard' } : {}),
      positions: [pos(`nda.${firm ? 'term' : 'liability'}`, `${kind} position`, kind, 'mutual', firm)],
    },
    diffFromFirm: firm ? null : emptyDiff(),
    ...over,
  };
}

export const compiled = (over: Partial<CompiledProfile> = {}): CompiledProfile => ({
  positions: [pos('nda.term', 'Term is two years at most', 'firm', 'mutual', true), pos('nda.liability', 'Cap liability at fees paid', 'person')],
  gateFloor: 'Tier2a',
  allowedTools: ['spaarke_review_nda'],
  allowedModelTiers: ['Fast', 'Standard'],
  defaultModelTier: 'Standard',
  layers: ['firm', 'role', 'person', 'matter'],
  overrides: [{ topicId: 'nda.liability', onBehalfOf: 'mutual', layer: 'person', replacedLayer: 'firm' }],
  versionHash: 'sha256:' + 'ab'.repeat(32),
  ...over,
});

export const editable = (kind: 'person' | 'matter', canEdit: boolean): EditableLayer => ({
  layer: kind,
  profileId: `profile-${kind}`,
  activeVersionNumber: 2,
  versions: [
    { versionId: PERSON_V2, versionNumber: 2, active: true, createdOn: '2026-12-09T10:00:00Z', modelTier: 'Standard' },
    { versionId: PERSON_V1, versionNumber: 1, active: false, createdOn: '2026-12-08T10:00:00Z', modelTier: 'Fast' },
  ],
  versionsTruncated: false,
  editable: canEdit,
});

/** A view with all four layers. `matterEditable` is the server's flag for the matter layer. */
export function view(matterEditable = true): ProfileView {
  const person = layer('person', true, {
    versionNumber: 2,
    versionId: PERSON_V2,
    diffFromFirm: emptyDiff({
      positions: [{ topicId: 'nda.liability', onBehalfOf: 'mutual', change: 'overrides-firm' }],
      layerGateFloor: 'Tier3',
      gateFloorEffect: 'raises',
    }),
  });
  return {
    compiled: compiled(),
    layers: [layer('firm', false), layer('role', false), person, layer('matter', matterEditable)],
    editable: [editable('person', true), editable('matter', matterEditable)],
  };
}

export const written = (versionNumber = 3, over: Partial<WriteResult> = {}): WriteResult => ({
  profileId: 'profile-person',
  versionId: 'new-version',
  versionNumber,
  compiled: compiled(),
  import: null,
  ...over,
});

export const failure = (over: Partial<ApiFailure> = {}): ApiFailure => ({
  status: 422,
  errorCode: null,
  detail: null,
  correlationId: 'corr-1',
  violations: [],
  importInfo: null,
  signInFailed: false,
  ...over,
});

export const ok = <T,>(value: T): ApiResult<T> => ({ ok: true, value });
export const refused = <T,>(f: ApiFailure): ApiResult<T> => ({ ok: false, failure: f });

export type MockApi = { [K in keyof ProfileApi]: jest.Mock<ReturnType<ProfileApi[K]>, Parameters<ProfileApi[K]>> };

export function mockApi(profile: ProfileView = view()): MockApi {
  return {
    get: jest.fn().mockResolvedValue(ok(profile)),
    put: jest.fn().mockResolvedValue(ok(written())),
    rollback: jest.fn().mockResolvedValue(ok(written())),
    importPerson: jest.fn().mockResolvedValue(ok(written())),
  } as unknown as MockApi;
}

/** An `ApiError` as `authenticatedFetch` throws it for a ProblemDetails answer. */
export function problem(status: number, errorCode: string | null, extra: Record<string, unknown> = {}): ApiError {
  return new ApiError(`HTTP ${status}`, status, { status, title: 'x', errorCode, ...extra } as never);
}

export { ApiError, AuthError };
