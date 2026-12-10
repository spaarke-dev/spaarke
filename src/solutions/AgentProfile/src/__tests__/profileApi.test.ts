import { createProfileApi, toFailure } from '../services/profileApi';
import { isConflict, describeFailure, VIOLATION_MESSAGES } from '../services/refusals';
import { parseMatterLaunch } from '../services/launch';
import { AuthError, MATTER_ID, failure, problem } from './testKit';

const BASE = 'https://bff.example.test';
const answer = (body: unknown) => jest.fn().mockResolvedValue({ json: async () => body });

describe('createProfileApi', () => {
  it('takes a HOST-ONLY base and adds the route per call, with no doubled slash', async () => {
    const fetchFn = answer({});
    const api = createProfileApi(fetchFn, `${BASE}/`);
    await api.get();
    await api.get(MATTER_ID);
    expect(fetchFn.mock.calls[0][0]).toBe(`${BASE}/api/agent-profile`);
    expect(fetchFn.mock.calls[1][0]).toBe(`${BASE}/api/agent-profile/matter/${MATTER_ID}`);
  });

  it('puts a layer with baseVersion always, 0 for a layer with no version', async () => {
    const fetchFn = answer({});
    const api = createProfileApi(fetchFn, BASE);
    const layer = { layer: 'person' as const, positions: [] };
    await api.put('person', layer, 4);
    await api.put('person', layer, 0);
    await api.put('matter', { ...layer, layer: 'matter' }, 1, MATTER_ID);
    expect(fetchFn.mock.calls[0][0]).toBe(`${BASE}/api/agent-profile/person`);
    expect(fetchFn.mock.calls[0][1]).toMatchObject({ method: 'PUT' });
    expect(JSON.parse(fetchFn.mock.calls[0][1].body)).toEqual({ layer, baseVersion: 4 });
    expect(JSON.parse(fetchFn.mock.calls[1][1].body)).toEqual({ layer, baseVersion: 0 });
    expect(fetchFn.mock.calls[2][0]).toBe(`${BASE}/api/agent-profile/matter/${MATTER_ID}`);
  });

  it('rolls back and imports through their routes', async () => {
    const fetchFn = answer({});
    const api = createProfileApi(fetchFn, BASE);
    await api.rollback('person', 'v-1', 3);
    await api.rollback('matter', 'v-2', 1, MATTER_ID);
    await api.importPerson('# md', 'mutual', 2);
    expect(fetchFn.mock.calls[0][0]).toBe(`${BASE}/api/agent-profile/person/rollback`);
    expect(JSON.parse(fetchFn.mock.calls[0][1].body)).toEqual({ versionId: 'v-1', baseVersion: 3 });
    expect(fetchFn.mock.calls[1][0]).toBe(`${BASE}/api/agent-profile/matter/${MATTER_ID}/rollback`);
    expect(fetchFn.mock.calls[2][0]).toBe(`${BASE}/api/agent-profile/person/import`);
    expect(JSON.parse(fetchFn.mock.calls[2][1].body)).toEqual({ markdown: '# md', side: 'mutual', baseVersion: 2 });
  });

  it('turns a thrown ProblemDetails into a failure that carries the violations and the import counts', async () => {
    const violations = [{ kind: 'ToolsWidened', layer: 'person', subject: 'spaarke_x' }];
    const importInfo = { sectionFound: true, positionsRead: 1, unmappedCount: 0, unmapped: [] };
    const fetchFn = jest
      .fn()
      .mockRejectedValue(problem(422, 'RATCHET_REFUSED', { violations, import: importInfo, correlationId: 'c-9', detail: '1-ratchet-violation(s)' }));
    const res = await createProfileApi(fetchFn, BASE).put('person', { layer: 'person', positions: [] }, 1);
    expect(res.ok).toBe(false);
    if (!res.ok) {
      expect(res.failure).toMatchObject({ status: 422, errorCode: 'RATCHET_REFUSED', violations, importInfo, correlationId: 'c-9' });
    }
  });

  it('a failed sign-in is its own failure', () => {
    expect(toFailure(new AuthError('no token')).signInFailed).toBe(true);
    expect(toFailure(new Error('offline'))).toMatchObject({ status: 0, signInFailed: false, detail: 'offline' });
  });
});

describe('refusals', () => {
  const codes = [
    'RATCHET_REFUSED',
    'SCHEMA_INVALID',
    'TOO_MANY_POSITIONS',
    'LAYER_READ_ONLY',
    'LAYER_MISMATCH',
    'VERSION_CONFLICT',
    'PROFILE_CHANGED',
    'VERSION_NOT_FOUND',
    'VERSION_LIMIT',
    'PROFILE_INACTIVE',
    'IMPORT_INVALID',
    'BODY_TOO_LARGE',
    'CALLER_UNRESOLVED',
    'NO_PROFILE',
    'PROFILE_INVALID',
    'PROFILE_UNAVAILABLE',
    'PROFILE_WRITE_UNKNOWN',
  ];

  it.each(codes)('%s has its own plain message', code => {
    const m = describeFailure(failure({ errorCode: code }));
    expect(m.title).not.toBe('The request was not completed');
    expect(m.body.length).toBeGreaterThan(10);
  });

  it('only the two conflict codes are conflicts', () => {
    expect(isConflict(failure({ errorCode: 'VERSION_CONFLICT' }))).toBe(true);
    expect(isConflict(failure({ errorCode: 'PROFILE_CHANGED' }))).toBe(true);
    expect(isConflict(failure({ errorCode: 'RATCHET_REFUSED' }))).toBe(false);
  });

  it('an unknown code or the matter access answers still get a message, never a guess', () => {
    expect(describeFailure(failure({ status: 404 })).title).toBe('Not found');
    expect(describeFailure(failure({ status: 403 })).title).toBe('Not allowed');
    expect(describeFailure(failure({ status: 500, errorCode: 'SOMETHING_NEW' })).body).toContain('SOMETHING_NEW');
    expect(describeFailure(failure({ signInFailed: true })).kind).toBe('sign-in');
  });

  it('names all ten ratchet violation kinds', () => {
    expect(Object.keys(VIOLATION_MESSAGES)).toHaveLength(10);
  });
});

describe('parseMatterLaunch', () => {
  it('reads matterId or id + typename, braces and case ignored', () => {
    expect(parseMatterLaunch({ matterId: `{${MATTER_ID.toUpperCase()}}` })).toBe(MATTER_ID);
    expect(parseMatterLaunch({ id: MATTER_ID, typename: 'sprk_matter' })).toBe(MATTER_ID);
  });

  it('opens the own profile for a missing, malformed or foreign id', () => {
    expect(parseMatterLaunch({})).toBeUndefined();
    expect(parseMatterLaunch({ matterId: 'not-a-guid' })).toBeUndefined();
    expect(parseMatterLaunch({ id: MATTER_ID, typename: 'sprk_project' })).toBeUndefined();
    // a bare id is not a matter id (K4)
    expect(parseMatterLaunch({ id: MATTER_ID })).toBeUndefined();
    expect(parseMatterLaunch({ matterId: MATTER_ID, typename: 'sprk_project' })).toBeUndefined();
  });
});
