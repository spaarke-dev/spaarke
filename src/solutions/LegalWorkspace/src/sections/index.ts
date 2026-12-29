/**
 * sections/index.ts — Barrel re-export for all section registrations.
 */

export {
  SECTION_REGISTRY,
  getSectionById,
  getSectionsByCategory,
} from "../sectionRegistry";
export { getStartedRegistration } from "./getStarted.registration";
export { quickSummaryRegistration } from "./quickSummary.registration";
export { latestUpdatesRegistration } from "./latestUpdates.registration";
export { todoRegistration } from "./todo.registration";
export { documentsRegistration } from "./documents.registration";
export { projectsRegistration } from "./projects.registration";
export { invoicesRegistration } from "./invoices.registration";
export { workAssignmentsRegistration } from "./workAssignments.registration";
export { mattersRegistration } from "./matters.registration";
export { dailyBriefingRegistration } from "./dailyBriefing/dailyBriefing.registration";
export { calendarRegistration } from "./calendar.registration";
export { composeEditorRegistration } from "./composeEditor.registration";
export { emailRegistration } from "./email.registration";
export { analysisHubRegistration } from "./analysisHub.registration";
export { worklistRegistration } from "./worklist.registration";
export { decisionRecordsRegistration } from "./decisionRecords.registration";
export { ipRegistration } from "./ip.registration";
export { docketingRegistration } from "./docketing.registration";
