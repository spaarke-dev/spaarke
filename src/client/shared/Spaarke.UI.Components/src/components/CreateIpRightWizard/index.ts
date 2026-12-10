/**
 * index.ts
 * Public barrel export for the CreateIpRightWizard shared library component (spaarke-ip-module-r1 task 042).
 *
 * Consumer usage:
 *   import { CreateIpRightWizard } from './components/CreateIpRightWizard';
 */

// Primary entry point -- the wizard component
export { CreateIpRightWizard, default } from './CreateIpRightWizard';
export type { ICreateIpRightWizardProps } from './CreateIpRightWizard';

// The form step
export { CreateIpRightStep } from './CreateIpRightStep';
export type { ICreateIpRightStepProps, IIpRightStepSnapshot } from './CreateIpRightStep';

// Data side (BFF lookups and the create) and the pure rules
export {
  IP_TYPE_OPTIONS,
  IpRightApiError,
  buildIpRightPayload,
  createIpRight,
  defaultIpStage,
  describeIpParent,
  fetchIpAllowedParents,
  fetchIpFilingTypes,
  fetchIpOffices,
  fetchIpStages,
  readIpRightSummary,
} from './ipRightService';
export type {
  IIpFilingTypeOption,
  IIpOffice,
  IIpParentOption,
  IIpRightCreateInput,
  IIpRightCreateResult,
  IIpStageOption,
  IpParentRule,
} from './ipRightService';
export { initialIpRightForm, ipFormProblem, readIpLaunchSeed, resolveIpType, toCreateInput } from './ipRightRules';
export type { IIpLaunchSeed, IIpRightFormState, IpFamilyMode } from './ipRightRules';
