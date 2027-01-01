/**
 * taskChoiceModel (spaarke-rules-engine-r1 task 408b-2).
 *
 * Pinned: which choices outlive a new preview; what a request names; which reasons are missing or too long, by the server's flag alone;
 * which later Tasks never come and which come only while another Task of their block is open; the count without the renewal sides; and
 * that an answer of another shape is not taken for a preview.
 */
import {
  createdTasks,
  effectNames,
  isDocketTaskPreview,
  keepTaskChoices,
  laterTaskEffect,
  leaveOutOf,
  reasonProblems,
  type DocketTaskChoices,
} from '../taskChoiceModel';
import { later, preview, task } from './taskChoiceKit';

const DATE = '2099-03-01';
const cleared = (...ids: string[]): DocketTaskChoices => new Map(ids.map(id => [id, { dueDate: DATE, reason: '' }]));
const withReason = (id: string, reason: string): DocketTaskChoices => new Map([[id, { dueDate: DATE, reason }]]);

describe('keepTaskChoices', () => {
  it('keeps a Task that is still there with the same date, with its reason', () => {
    expect(keepTaskChoices(withReason('a', 'Settled'), preview()).get('a')).toEqual({
      dueDate: DATE,
      reason: 'Settled',
    });
  });

  it.each([
    ['is gone', preview({ tasks: [task('b')] })],
    ['has another date', preview({ tasks: [task('a', { dueDate: '2099-04-01' })] })],
    ['can no longer be left out', preview({ tasks: [task('a', { canBeLeftOut: false })] })],
    ['is where no Task can be left out', preview({ canLeaveOut: false })],
  ])('drops a Task that %s', (_, next) => {
    expect(keepTaskChoices(cleared('a'), next).size).toBe(0);
  });
});

describe('leaveOutOf', () => {
  it('names the cleared Tasks in the order of the plan, with the date shown and the reason, or none', () => {
    const choices: DocketTaskChoices = new Map([
      ['c', { dueDate: DATE, reason: '   ' }],
      ['a', { dueDate: DATE, reason: '  Settled ' }],
    ]);
    expect(leaveOutOf(choices, preview())).toEqual([
      { taskId: 'a', dueDate: DATE, reason: 'Settled' },
      { taskId: 'c', dueDate: DATE, reason: null },
    ]);
  });
});

describe('reasonProblems', () => {
  it('asks for a reason only where the server says so, whatever the class', () => {
    const plan = preview({
      tasks: [
        task('a', { taskClass: 'Optional', reasonRequired: true }),
        task('b', { taskClass: 'Mandatory', reasonRequired: false }),
      ],
    });
    expect(reasonProblems(cleared('a', 'b'), plan)).toEqual([{ taskId: 'a', problem: 'missing' }]);
    expect(reasonProblems(withReason('a', '  '), plan)).toEqual([{ taskId: 'a', problem: 'missing' }]);
    expect(reasonProblems(withReason('a', 'Settled'), plan)).toEqual([]);
  });

  it('takes 500 characters and no more, also for an optional reason', () => {
    expect(reasonProblems(withReason('b', 'x'.repeat(500)), preview())).toEqual([]);
    expect(reasonProblems(withReason('b', 'x'.repeat(501)), preview())).toEqual([{ taskId: 'b', problem: 'tooLong' }]);
  });
});

describe('laterTaskEffect', () => {
  const plan = preview({
    laterTasks: [
      { taskIds: ['a', 'b'], later: [later('On miss of a', ['a']), later('On date of b', [], ['b']), later('Other')] },
      { taskIds: ['c'], later: [later('After c')] },
    ],
  });

  it.each([
    ['nothing is cleared', [], [], []],
    ['a Task that starts one is cleared', ['a'], ['On miss of a'], [['On date of b', 'Other']]],
    ['a Task whose date one is calculated from is cleared', ['b'], ['On date of b'], [['On miss of a', 'Other']]],
    ['a whole block is cleared', ['a', 'b'], ['On miss of a', 'On date of b', 'Other'], []],
    ['another block is cleared', ['c'], ['After c'], []],
  ])('when %s', (_, ids, never, whileOpen) => {
    expect(laterTaskEffect(cleared(...ids), plan)).toEqual({ never, whileOpen });
  });

  it('keeps the blocks apart', () => {
    const two = preview({
      laterTasks: [
        { taskIds: ['a', 'b'], later: [later('One')] },
        { taskIds: ['c', 'd'], later: [later('Two')] },
      ],
    });
    expect(laterTaskEffect(cleared('a', 'c'), two).whileOpen).toEqual([['One'], ['Two']]);
  });
});

describe('createdTasks', () => {
  const side = task('r', { canBeLeftOut: false, alternative: 'OpenTasks' });

  it('counts the Tasks that stay ticked', () => {
    expect(createdTasks(cleared('a'), preview())).toEqual({ created: 2, all: 3 });
    expect(createdTasks(cleared(), preview({ tasks: [] }))).toEqual({ created: 0, all: 0 });
  });

  it('leaves the sides of a renewal period out, and says nothing when only they may come', () => {
    expect(createdTasks(cleared(), preview({ tasks: [task('a'), side] }))).toEqual({ created: 1, all: 1 });
    expect(createdTasks(cleared('a'), preview({ tasks: [task('a'), side] }))).toBeNull();
    expect(createdTasks(cleared(), preview({ tasks: [side] }))).toBeNull();
  });
});

describe('effectNames', () => {
  it('names each kind once, in words, and no key', () => {
    const names = effectNames([
      { kind: 'CloseTask', key: 'purpose-1' },
      { kind: 'CloseTask', key: 'purpose-2' },
      { kind: 'SomethingNew', key: 'constructor' },
      { kind: 'constructor', key: 'x' },
    ]);
    expect(names).toEqual(['closes Tasks that are open now', 'makes another change']);
  });
});

describe('isDocketTaskPreview', () => {
  it('takes the server shape', () => {
    expect(isDocketTaskPreview(preview({ laterTasks: [{ taskIds: ['a'], later: [later('x', ['a'])] }] }))).toBe(true);
  });

  it.each([
    ['nothing', null],
    ['no list of Tasks', { ...preview(), tasks: null }],
    ['a Task without an id', { ...preview(), tasks: [{ name: 'x' }] }],
    ['no word on leaving out', { ...preview(), canLeaveOut: undefined }],
    ['a later Task without its lists', { ...preview(), laterTasks: [{ taskIds: ['a'], later: [{ name: 'x' }] }] }],
    ['no list of facts', { ...preview(), unavailableFacts: undefined }],
  ])('does not take %s', (_, value) => {
    expect(isDocketTaskPreview(value)).toBe(false);
  });
});
