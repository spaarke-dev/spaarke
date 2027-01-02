/** Dataverse sprk_matter entity */
export interface IMatter {
  sprk_matterid: string;
  sprk_name: string;
  sprk_mattername?: string;
  sprk_matternumber?: string;
  sprk_matterdescription?: string;
  /** Display name from sprk_mattertype_ref lookup (populated via formatted value mapping). */
  matterTypeName?: string;
  /** Display name from sprk_practicearea_ref lookup (populated via formatted value mapping). */
  practiceAreaName?: string;
  sprk_practicearea?: string;
  sprk_totalbudget: number;
  sprk_totalspend: number;
  sprk_utilizationpercent: number;
  sprk_budgetcontrols_grade?: string;  // A-F
  sprk_guidelinescompliance_grade?: string;  // A-F
  sprk_outcomessuccess_grade?: string;  // A-F
  sprk_overdueeventcount: number;
  _sprk_organization_value?: string;  // Lookup GUID
  _sprk_leadattorney_value?: string;  // Lookup GUID
  _modifiedby_value?: string;  // Lookup GUID
  _sprk_assignedattorney1_value?: string;  // Lookup GUID (contact)
  _sprk_assignedparalegal1_value?: string;  // Lookup GUID (contact)
  sprk_status?: number;  // Option set
  statuscode?: number;  // Standard Dataverse statuscode
  /** Display name from statuscode (populated via formatted value mapping). */
  statuscodeName?: string;
  createdon: string;  // ISO date
  modifiedon: string;  // ISO date
}

/**
 * Dataverse sprk_event entity — calendar-only after R3.
 *
 * Per R3 FR-29 / OS-1, the four legacy event-todo fields (`sprk_todoflag`,
 * `sprk_todostatus`, `sprk_todocolumn`, `sprk_todopinned`) are removed from
 * `sprk_event` in Phase 1. LegalWorkspace's SmartToDo widget no longer
 * references this interface for todo state; it remains here for the
 * ActivityFeed (Updates Feed) which renders sprk_event records.
 */
export interface IEvent {
  sprk_eventid: string;
  sprk_eventname: string;
  /** Display name from sprk_eventtype_ref lookup (populated via formatted value mapping). */
  eventTypeName?: string;
  sprk_description?: string;  // Multiline Text, 2000 chars
  sprk_priority?: number;  // Choice: 0=Low, 1=Normal, 2=High, 3=Urgent
  sprk_priorityscore?: number;  // 0-100
  sprk_effortscore?: number;  // 0-100
  sprk_estimatedminutes?: number;
  sprk_priorityreason?: string;
  sprk_effortreason?: string;
  sprk_regardingrecordid?: string;   // Text field: GUID of associated matter/project
  sprk_regardingrecordname?: string; // Text field: display name of associated matter/project
  /** Display name from sprk_regardingrecordtype lookup (populated via formatted value mapping). */
  regardingRecordTypeName?: string;
  /** Display name from sprk_assignedto contact lookup (populated via formatted value mapping). */
  assignedToName?: string;
  sprk_duedate?: string;  // ISO date
  createdon: string;
  modifiedon: string;
}

/**
 * Dataverse sprk_todo entity — the one definition lives in `@spaarke/smart-todo-components` (`src/types/entities.ts`),
 * which the SmartTodo Code Page uses too (#3122). Re-exported so this file's importers keep their path.
 */
export type { ITodo } from '@spaarke/smart-todo-components';

/** Dataverse sprk_project entity */
export interface IProject {
  sprk_projectid: string;
  sprk_name: string;
  sprk_projectnumber?: string;
  sprk_projectname?: string;
  sprk_projectdescription?: string;
  /** Display name from sprk_projecttype_ref lookup (populated via formatted value mapping). */
  projectTypeName?: string;
  sprk_practicearea?: string;
  _sprk_owner_value?: string;
  _modifiedby_value?: string;  // Lookup GUID
  _sprk_assignedattorney1_value?: string;  // Lookup GUID (contact)
  _sprk_assignedparalegal1_value?: string;  // Lookup GUID (contact)
  sprk_status?: number;
  statuscode?: number;  // Standard Dataverse statuscode
  /** Display name from statuscode (populated via formatted value mapping). */
  statuscodeName?: string;
  sprk_budgetused?: number;
  createdon: string;
  modifiedon: string;
}

/** Dataverse sprk_document entity */
export interface IDocument {
  sprk_documentid: string;
  sprk_documentname: string;
  sprk_documentdescription?: string;
  /** Display name from sprk_documenttype choice field (populated via formatted value mapping). */
  documentTypeName?: string;
  sprk_description?: string;
  sprk_filetype?: string;           // Text: "pdf", "docx", "xlsx", etc.
  sprk_workspaceflag?: boolean;
  sprk_filesummary?: string;        // AI-generated summary
  sprk_filetldr?: string;           // AI-generated TL;DR
  _sprk_checkedoutby_value?: string; // Contact lookup GUID
  /** Display name from sprk_checkedoutby contact lookup (populated via formatted value mapping). */
  checkedOutByName?: string;
  statuscode?: number;              // 1=Draft, 421500001=Checked Out, 421500002=Check In, 2=Locked
  /** Display name from statuscode (populated via formatted value mapping). */
  statuscodeName?: string;
  _ownerid_value?: string;          // Lookup GUID
  _createdby_value?: string;        // Lookup GUID
  _modifiedby_value?: string;       // Lookup GUID
  _sprk_matter_value?: string;      // Lookup GUID
  createdon?: string;               // ISO date
  modifiedon: string;
}

/** Dataverse sprk_invoice entity */
export interface IInvoice {
  sprk_invoiceid: string;
  sprk_name: string;
  sprk_invoicenumber?: string;
  sprk_invoicedate?: string;  // calendar day: "yyyy-MM-dd" once the column is Date Only, a midnight UTC timestamp before (#3859)
  sprk_vendororg?: string;
  sprk_description?: string;
  statuscode?: number;  // Standard Dataverse statuscode
  /** Display name from statuscode (populated via formatted value mapping). */
  statuscodeName?: string;
  _ownerid_value?: string;  // Lookup GUID
  _modifiedby_value?: string;  // Lookup GUID
  _sprk_assignedattorney1_value?: string;  // Lookup GUID (contact)
  _sprk_assignedparalegal1_value?: string;  // Lookup GUID (contact)
  createdon: string;
  modifiedon: string;
}

/** Dataverse sprk_organization entity */
export interface IOrganization {
  sprk_organizationid: string;
  sprk_name: string;
}

/** Dataverse sprk_contact entity */
export interface IContact {
  sprk_contactid: string;
  sprk_name: string;
  sprk_email?: string;
}

/** Generic lookup item for Dataverse reference table searches. */
export interface ILookupItem {
  id: string;
  name: string;
}
