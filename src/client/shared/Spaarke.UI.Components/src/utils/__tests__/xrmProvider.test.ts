/**
 * xrmProvider — the one Xrm access shim behind the LegalWorkspace and SmartTodo Code Pages (#3122).
 * It replaces two per-page copies that differed only in their log prefix; these pin the shared behaviour.
 */
import { getSpeContainerIdFromBusinessUnit, getUserId, getWebApi } from '../xrmProvider';

const ID = 'A1B2C3D4-0000-4000-8000-000000000001';
const CLEAN = ID.toLowerCase();
const BU = 'b0000000-0000-4000-8000-0000000000bb';

const originalParent = window.parent;

afterEach(() => {
  delete (window as any).Xrm;
  Object.defineProperty(window, 'parent', { value: originalParent, writable: true, configurable: true });
  jest.restoreAllMocks();
});

describe('getWebApi', () => {
  it('returns Xrm.WebApi from the host frame', () => {
    const webApi = { retrieveRecord: jest.fn() };
    (window as any).Xrm = { WebApi: webApi };
    expect(getWebApi()).toBe(webApi);
  });

  it('returns null when there is no Xrm', () => {
    expect(getWebApi()).toBeNull();
  });
});

describe('getUserId', () => {
  it('strips the braces from the global-context user id', () => {
    (window as any).Xrm = { Utility: { getGlobalContext: () => ({ getUserId: () => `{${ID}}` }) } };
    expect(getUserId()).toBe(CLEAN);
  });

  it('falls back to the global-context userSettings.userId', () => {
    (window as any).Xrm = { Utility: { getGlobalContext: () => ({ userSettings: { userId: `{${ID}}` } }) } };
    expect(getUserId()).toBe(CLEAN);
  });

  it('returns an empty string and warns when no frame has a user id', () => {
    const warn = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    expect(getUserId()).toBe('');
    expect(warn).toHaveBeenCalled();
  });
});

describe('getSpeContainerIdFromBusinessUnit', () => {
  const withUser = () => {
    (window as any).Xrm = { Utility: { getGlobalContext: () => ({ getUserId: () => `{${ID}}` }) } };
  };

  it('reads sprk_containerid from the expanded business unit', async () => {
    withUser();
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
    const retrieveRecord = jest.fn().mockResolvedValue({ businessunitid: { sprk_containerid: 'container-1' } });

    await expect(getSpeContainerIdFromBusinessUnit({ retrieveRecord })).resolves.toBe('container-1');
    expect(retrieveRecord).toHaveBeenCalledTimes(1);
    expect(retrieveRecord.mock.calls[0][0]).toBe('systemuser');
    expect(retrieveRecord.mock.calls[0][1]).toBe(CLEAN);
  });

  it('queries the business unit directly when the expand carries no container', async () => {
    withUser();
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
    const retrieveRecord = jest
      .fn()
      .mockResolvedValueOnce({ _businessunitid_value: BU })
      .mockResolvedValueOnce({ sprk_containerid: 'container-2' });

    await expect(getSpeContainerIdFromBusinessUnit({ retrieveRecord })).resolves.toBe('container-2');
    expect(retrieveRecord).toHaveBeenLastCalledWith('businessunit', BU, '?$select=sprk_containerid');
  });

  it('returns an empty string when the user id cannot be resolved', async () => {
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    const retrieveRecord = jest.fn();
    await expect(getSpeContainerIdFromBusinessUnit({ retrieveRecord })).resolves.toBe('');
    expect(retrieveRecord).not.toHaveBeenCalled();
  });

  it('returns an empty string when the lookup throws', async () => {
    withUser();
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    const retrieveRecord = jest.fn().mockRejectedValue(new Error('boom'));
    await expect(getSpeContainerIdFromBusinessUnit({ retrieveRecord })).resolves.toBe('');
  });
});
