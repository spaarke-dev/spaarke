/**
 * createXrmWebApi — the lazy Xrm.WebApi bridge EmailPage and CommunicationReconciliation each built (#3052).
 *
 * Must-fire: each call is forwarded to the CURRENT `Xrm.WebApi` with its arguments, resolved at call time (Xrm may appear after the bridge is
 * built). Must-not-fire: building the bridge never touches Xrm, and a call with no `Xrm.WebApi` throws the page-named error rather than
 * reaching into undefined.
 */
const mockGetXrm = jest.fn();
jest.mock('@spaarke/ui-components', () => ({
  getXrm: () => mockGetXrm(),
}));

import { createXrmWebApi } from '../createXrmWebApi';

describe('createXrmWebApi', () => {
  beforeEach(() => {
    mockGetXrm.mockReset();
  });

  it('does not touch Xrm until a call is made', () => {
    createXrmWebApi('Email');
    expect(mockGetXrm).not.toHaveBeenCalled();
  });

  it('forwards each call, with its arguments, to Xrm.WebApi resolved at call time', async () => {
    const webApi = {
      retrieveMultipleRecords: jest.fn().mockResolvedValue({ entities: [{ id: 'a' }] }),
      retrieveRecord: jest.fn().mockResolvedValue({ id: 'b' }),
      updateRecord: jest.fn().mockResolvedValue({ id: 'c' }),
    };
    const bridge = createXrmWebApi('Email');
    mockGetXrm.mockReturnValue({ WebApi: webApi }); // Xrm appears AFTER the bridge was built

    await expect(bridge.retrieveMultipleRecords('contact', '?$top=1', 5)).resolves.toEqual({ entities: [{ id: 'a' }] });
    await expect(bridge.retrieveRecord?.('contact', 'id-1', '?$select=name')).resolves.toEqual({ id: 'b' });
    await expect(bridge.updateRecord('contact', 'id-1', { name: 'x' })).resolves.toEqual({ id: 'c' });

    expect(webApi.retrieveMultipleRecords).toHaveBeenCalledWith('contact', '?$top=1', 5);
    expect(webApi.retrieveRecord).toHaveBeenCalledWith('contact', 'id-1', '?$select=name');
    expect(webApi.updateRecord).toHaveBeenCalledWith('contact', 'id-1', { name: 'x' });
  });

  it('throws the page-named error when there is no Xrm.WebApi (and not before)', () => {
    const bridge = createXrmWebApi('Reconciliation');

    mockGetXrm.mockReturnValue(null);
    expect(() => bridge.retrieveMultipleRecords('contact')).toThrow(
      'Xrm.WebApi is not available. The Reconciliation code page requires a Dataverse-hosted context.'
    );

    mockGetXrm.mockReturnValue({});
    expect(() => bridge.updateRecord('contact', 'id-1', {})).toThrow(
      'Xrm.WebApi is not available. The Reconciliation code page requires a Dataverse-hosted context.'
    );
  });
});
