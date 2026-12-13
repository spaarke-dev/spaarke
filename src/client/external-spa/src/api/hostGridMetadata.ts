/**
 * hostGridMetadata — the column metadata of the two record-route lists the shared grid draws from route DTOs
 * (spaarke-SPA-external-access-platform-r4 D-25, #2960).
 *
 * WHY. The shared grid reads its entity's column metadata through the Dataverse client
 * (`GET /api/v1/external/api/dataverse/metadata/{entity}`), which the BFF answers only for an entity that has an external
 * module. A record's Events list (`GET /{root}/{id}/events`) and an invoice's Files list (`GET /invoices/{id}/files`) have
 * no module: their rows are route DTOs (`ODataEvent`, `InvoiceFileItem`), not Dataverse tables, and the grid is handed them
 * by the host (`rowSource`). So the host describes the DTO's wire shape here and `gridDataverseClient` answers
 * `retrieveEntityMetadata` for these two lists from it, never from the BFF.
 *
 * TYPED AGAINST THE DTO. Each attribute table is checked with `satisfies` against `keyof` its DTO, so a field renamed or
 * removed in `web-api-client.ts` stops compiling here (an unknown key is an excess-property error), and
 * `hostGridMetadata.test` asserts that every column a grid configuration lays out is described.
 *
 * LABELS. The status and priority option sets are DERIVED from `components/events/eventFields.ts` (the one map the Events
 * list, the Event record and the Add / Edit dialogs already share), never copied.
 *
 * The entity names are the grid configurations' `entity` (`sprk_event`, `sprk_storedfile`); no Dataverse call is made for
 * either, and nothing here is a Dataverse column list (the module allow-lists are untouched).
 */
import type {
  EntityAttributeMetadata,
  EntityMetadata,
  OptionSetOption,
} from '@spaarke/ui-components/services/IDataverseClient';
import { EVENT_PRIORITY_OPTIONS, EVENT_STATUS_LABELS } from '../components/events/eventFields';
import type { InvoiceFileItem, ODataEvent } from './web-api-client';

/** The grid configuration `entity` of a record's Events list. */
export const EVENT_GRID_ENTITY = 'sprk_event';

/** The grid configuration `entity` of an invoice's Files list. */
export const INVOICE_FILE_GRID_ENTITY = 'sprk_storedfile';

/** Attribute descriptions keyed by DTO field: a key that is not a field of the DTO does not compile. */
type DtoAttributes<Dto> = { [K in keyof Dto]?: EntityAttributeMetadata };

const eventStatusOptions: OptionSetOption[] = Object.entries(EVENT_STATUS_LABELS).map(([value, label]) => ({
  value: Number(value),
  label,
}));

const eventPriorityOptions: OptionSetOption[] = EVENT_PRIORITY_OPTIONS.map(o => ({ value: o.value, label: o.label }));

const EVENT_ATTRIBUTES = {
  sprk_eventid: { attributeType: 'Uniqueidentifier', isPrimaryId: true },
  sprk_name: { attributeType: 'String', isPrimaryName: true, displayName: 'Event' },
  eventTypeName: { attributeType: 'String', displayName: 'Type' },
  sprk_status: { attributeType: 'Picklist', displayName: 'Status', optionSet: eventStatusOptions },
  sprk_priority: { attributeType: 'Picklist', displayName: 'Priority', optionSet: eventPriorityOptions },
  // A calendar date ("yyyy-MM-dd"): never read as a UTC instant.
  sprk_duedate: { attributeType: 'DateTime', dateTimeBehavior: 'DateOnly', displayName: 'Due' },
  assignedToName: { attributeType: 'String', displayName: 'Assigned to' },
  sprk_description: { attributeType: 'String', displayName: 'Description' },
  createdon: { attributeType: 'DateTime', dateTimeBehavior: 'UserLocal', displayName: 'Added' },
  isTask: { attributeType: 'Boolean', displayName: 'Task' },
} satisfies DtoAttributes<ODataEvent>;

const INVOICE_FILE_ATTRIBUTES = {
  id: { attributeType: 'Uniqueidentifier', isPrimaryId: true },
  fileName: { attributeType: 'String', isPrimaryName: true, displayName: 'File' },
  contentType: { attributeType: 'String', displayName: 'Type' },
  sizeBytes: { attributeType: 'Integer', displayName: 'Size' },
  createdOn: { attributeType: 'DateTime', dateTimeBehavior: 'UserLocal', displayName: 'Added' },
  scanStatus: { attributeType: 'String', displayName: 'Status' },
} satisfies DtoAttributes<InvoiceFileItem>;

/** The metadata the host answers for a grid entity whose rows are route DTOs; absent for every Dataverse entity. */
const HOST_GRID_METADATA: Readonly<Record<string, EntityMetadata>> = {
  [EVENT_GRID_ENTITY]: {
    primaryIdAttribute: 'sprk_eventid' satisfies keyof ODataEvent,
    primaryNameAttribute: 'sprk_name' satisfies keyof ODataEvent,
    attributes: EVENT_ATTRIBUTES,
  },
  [INVOICE_FILE_GRID_ENTITY]: {
    primaryIdAttribute: 'id' satisfies keyof InvoiceFileItem,
    primaryNameAttribute: 'fileName' satisfies keyof InvoiceFileItem,
    attributes: INVOICE_FILE_ATTRIBUTES,
  },
};

/**
 * The host's own metadata for `entityName`, or `undefined` when the entity is a Dataverse entity the BFF describes. A copy
 * is returned, so a consumer cannot change the shared definition.
 */
export function hostGridMetadataFor(entityName: string): EntityMetadata | undefined {
  if (!Object.prototype.hasOwnProperty.call(HOST_GRID_METADATA, entityName)) return undefined;
  return structuredClone(HOST_GRID_METADATA[entityName]);
}
