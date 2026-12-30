/**
 * Xrm WebApi type definitions for standalone HTML web resources.
 *
 * These types mirror the subset of ComponentFramework.WebApi used by
 * DataverseService and MatterService. At runtime, the actual Xrm.WebApi
 * object provides these methods identically to the PCF context.webAPI.
 *
 * This avoids importing @types/powerapps-component-framework in a non-PCF project.
 *
 * The definitions live in `@spaarke/ui-components` (`types/WebApiLike`, exported from `pcf-safe`) — the
 * one client copy (#3100). This file re-exports them so existing `../types/xrm` imports keep working.
 */

export type {
  WebApiEntity,
  WebApiRetrieveMultipleResult as RetrieveMultipleResult,
  IWebApi,
} from '@spaarke/ui-components/types/WebApiLike';
