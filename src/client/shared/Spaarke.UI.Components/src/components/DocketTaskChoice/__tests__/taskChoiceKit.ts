/** A preview as the server answers it, for the DocketTaskChoice tests. */
import type { DocketPreviewTask, DocketTaskPreview } from '../taskChoiceModel';

export const task = (taskId: string, overrides: Partial<DocketPreviewTask> = {}): DocketPreviewTask => ({
  taskId,
  dueDate: '2099-03-01',
  name: `Task ${taskId}`,
  taskClass: 'Optional',
  canBeLeftOut: true,
  reasonRequired: false,
  alternative: null,
  ...overrides,
});

export const preview = (overrides: Partial<DocketTaskPreview> = {}): DocketTaskPreview => ({
  canLeaveOut: true,
  tasks: [task('a', { taskClass: 'Mandatory', reasonRequired: true }), task('b'), task('c')],
  stays: [],
  laterTasks: [],
  unavailableFacts: [],
  ...overrides,
});

export const later = (name: string, onMissOrOutcomeOf: string[] = [], onCompletionDateOf: string[] = []) => ({
  name,
  taskClass: 'Recommended',
  onMissOrOutcomeOf,
  onCompletionDateOf,
});
