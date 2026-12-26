/**
 * The `@spaarke/ui-components` modules this pane's services import, at their source, for the node jest harness
 * (jest.config.cjs maps `@spaarke/ui-components` here):
 *  - the BFF child-write seam (`splitFilingPayload`, the shared filing rule) — task 147 r1c-v1;
 *  - the ONE `cleanGuid` (`utils/guid`) — master #1121 converged the pane's id cleaning on it;
 *  - the ONE Xrm lookup `getXrm` (`utils/xrmContext`, dependency-free) — task 081 moved `eventService`'s
 *    WebApi read onto it (merge of master into #1309).
 * None needs the built library or Fluent. Sweep integration (147 x master 400cda274).
 */
export * from '../../../../client/shared/Spaarke.UI.Components/src/utils/adapters/bffChildWriteAdapter';
export { cleanGuid } from '../../../../client/shared/Spaarke.UI.Components/src/utils/guid';
// The date-only helpers the date renderer reads (task 405h: the form renderer is rendered in a test).
export { formatDateOnly, parseDueDate } from '../../../../client/shared/Spaarke.UI.Components/src/utils/dateLocal';
export { getXrm } from '../../../../client/shared/Spaarke.UI.Components/src/utils/xrmContext';
// The ONE regarding-record-URL rule (task 045f) and the modal sizes `sidePaneService` reads — both dependency-free.
export * from '../../../../client/shared/Spaarke.UI.Components/src/utils/safeRegardingRecordUrl';
export { OOB_MODAL_SIZES } from '../../../../client/shared/Spaarke.UI.Components/src/utils/adapters/oobModalSizes';
