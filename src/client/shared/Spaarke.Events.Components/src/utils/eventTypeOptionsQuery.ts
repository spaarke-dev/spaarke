/**
 * The Calendar widget's Event Type filter options (task 130): the ACTIVE `sprk_eventtype_ref` rows a person may pick, by name.
 *
 * Rules engine Q-301-1 (owner 2026-12-09): a row the rules catalog manages (`sprk_catalogkind` set, about 1,600 of them) is never
 * offered to a person. The rule is in the query, so the 200 rows read are pickable ones; a filter on the result could leave the
 * list full of catalog rows and cut hand-maintained types off.
 *
 * Its own module (not inline in the widget) so a test can pin the query without rendering the widget.
 */
import { PICKABLE_EVENT_TYPE_ODATA_FILTER } from '../../../Spaarke.UI.Components/src/components/LookupField/lookupFilters';

export const EVENT_TYPE_OPTIONS_QUERY =
  '?$select=sprk_eventtype_refid,sprk_name' +
  `&$filter=statecode eq 0 and ${PICKABLE_EVENT_TYPE_ODATA_FILTER}` +
  '&$orderby=sprk_name asc' +
  '&$top=200';
