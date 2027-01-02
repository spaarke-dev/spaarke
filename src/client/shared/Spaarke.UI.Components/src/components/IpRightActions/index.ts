/**
 * index.ts
 * Public barrel for the IP "Right actions" dialog (spaarke-ip-module-r1, right-actions slice): change a right's stage, base dates
 * and key fields, or reinstate a right that is closed as lapsed, through their typed BFF routes. And the three commands of the IP
 * Renewal form: close a period, report it as closed by mistake, record its true outcome. And the change of the decision on a period.
 */
export { IpRightActionsDialog, default } from './IpRightActionsDialog';
export type { IIpRightActionsDialogProps, IpRightActionsTab } from './IpRightActionsDialog';

export {
  IP_BASE_DATE_COLUMNS,
  IP_RIGHT_ACTIONS_NAME,
  IP_RIGHT_KEY_FIELDS,
  IpRightActionError,
  NO_RIGHT_NAMED,
  bareGuidOrEmpty,
  buildBaseDateChange,
  buildKeyFieldChange,
  buildStageChange,
  changeIpRightBaseDates,
  changeIpRightKeyFields,
  changeIpRightStage,
  fetchIpClosedReasonChoices,
  fetchIpDateSourceTypes,
  fetchIpRightStageChoices,
  readIpRightActionsLaunch,
  readIpRightForActions,
  readIpRightNames,
} from './ipRightActionsService';
export type {
  IIpActionProblem,
  IIpBaseDateAnswer,
  IIpClosedReasonChoice,
  IIpDatesForm,
  IIpFollowedRight,
  IIpKeyFieldsForm,
  IIpRightCurrent,
  IIpStageChoice,
  IIpStageForm,
  IpBaseDateColumn,
  IpDateSourceTypes,
  IpFollowOutcome,
  IpRightKeyField,
} from './ipRightActionsService';

export { IpRenewalActions } from './IpRenewalActions';
export type { IIpRenewalActionsProps } from './IpRenewalActions';
export { IP_RENEWAL_ACTIONS, readIpRenewalActionsLaunch } from './ipRenewalActionsService';
export type { IIpRenewalLaunch, IpRenewalAction } from './ipRenewalActionsService';
