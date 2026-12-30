/**
 * createXrmWebApi — the lazy `Xrm.WebApi` bridge a Dataverse-hosted code page hands `EmailWorkspace` / `ReconciliationWorkspace`.
 *
 * EmailPage and CommunicationReconciliation each built this object (#3052). It satisfies {@link EmailWorkspaceWebApi}: both
 * `IResolverWriteContext['webApi']` (the additive regarding write) and `IPolymorphicPickerWebApi` (the embedded "Change / Link another"
 * picker). `Xrm.WebApi` is resolved at CALL time, so construction never throws even before Xrm is available; only an individual call does,
 * if Xrm truly never becomes available. ADR-012: the shared components stay Xrm-agnostic; the host page builds this and passes it in.
 */
import { getXrm } from '@spaarke/ui-components';
import type { EmailWorkspaceWebApi } from './EmailWorkspace.types';

/**
 * @param pageName the page's name in the "not available" error, e.g. `"Email"`: "The Email code page requires a Dataverse-hosted context."
 */
export function createXrmWebApi(pageName: string): EmailWorkspaceWebApi {
  function requireXrmWebApi() {
    const xrm = getXrm();
    if (!xrm?.WebApi) {
      throw new Error(`Xrm.WebApi is not available. The ${pageName} code page requires a Dataverse-hosted context.`);
    }
    return xrm.WebApi;
  }

  return {
    retrieveMultipleRecords: (entityLogicalName: string, query?: string, maxPageSize?: number) =>
      requireXrmWebApi().retrieveMultipleRecords(entityLogicalName, query, maxPageSize),
    retrieveRecord: (entityLogicalName: string, id: string, options?: string) =>
      requireXrmWebApi().retrieveRecord(entityLogicalName, id, options),
    updateRecord: (entityLogicalName: string, id: string, data: Record<string, unknown>) =>
      requireXrmWebApi().updateRecord(entityLogicalName, id, data),
  };
}
