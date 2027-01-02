/** #5206: a linked record is kept under the message's own lookup, the name its review slot has. */
import { COMMUNICATION_REGARDING_FIELDS } from '../../../logic/connections';
import { DEFAULT_LINK_CATALOG, fieldFor } from '../EmailConnectionsReview.helpers';

test('every review slot and its linked record have one name, the contact included', () => {
  for (const { entityType, field } of COMMUNICATION_REGARDING_FIELDS) expect(fieldFor(entityType)).toBe(field);
  expect(DEFAULT_LINK_CATALOG.find(c => c.logicalName === 'contact')?.regardingField).toBe('sprk_regardingperson');
});
