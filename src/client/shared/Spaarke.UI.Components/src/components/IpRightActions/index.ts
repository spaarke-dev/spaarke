/**
 * index.ts
 * Public barrel for the IP "Right actions" dialog (spaarke-ip-module-r1, right-actions slice): change a right's stage, base dates
 * and key fields, or reinstate a right that is closed as lapsed, through their typed BFF routes.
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
  fetchIpRightStageChoices,
  readIpRightActionsLaunch,
  readIpRightForActions,
} from './ipRightActionsService';
export type {
  IIpActionProblem,
  IIpClosedReasonChoice,
  IIpDatesForm,
  IIpKeyFieldsForm,
  IIpRightCurrent,
  IIpStageChoice,
  IIpStageForm,
  IpBaseDateColumn,
  IpRightKeyField,
} from './ipRightActionsService';
