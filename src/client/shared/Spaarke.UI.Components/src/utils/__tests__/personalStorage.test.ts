let personId: string | undefined;
jest.mock('../xrmContext', () => ({ getCurrentUserId: () => personId }));

 
import { personalKey, personalStorage } from '../personalStorage';

beforeEach(() => {
  localStorage.clear();
  sessionStorage.clear();
  personId = '{PERSON-1}';
});

it('keeps each person their own value under the same key', () => {
  personalStorage()!.setItem('key', 'one');
  personId = 'person-2';
  expect(personalStorage()!.getItem('key')).toBeNull();
  personalStorage()!.setItem('key', 'two');
  personalStorage()!.removeItem('other');

  personId = 'person-1';
  expect(personalStorage()!.getItem('key')).toBe('one');
  personalStorage()!.removeItem('key');
  expect({ ...localStorage }).toEqual({ [personalKey('key', 'person-2')]: 'two' });
});

it('names only the keys of the person', () => {
  localStorage.setItem('unnamed', 'x');
  personalStorage()!.setItem('mine', '1');
  personId = 'person-2';
  personalStorage()!.setItem('theirs', '2');
  expect(personalStorage()!.keys()).toEqual(['theirs']);
});

it('is not there while the person is not known', () => {
  personId = undefined;
  expect(personalStorage()).toBeNull();
  expect(personalStorage('sessionStorage')).toBeNull();
});

it('uses the storage of the browser tab when asked', () => {
  personalStorage('sessionStorage')!.setItem('key', 'one');
  expect(localStorage).toHaveLength(0);
  expect(sessionStorage.getItem(personalKey('key', 'person-1'))).toBe('one');
});

it('is not there when the browser refuses its storage', () => {
  const original = Object.getOwnPropertyDescriptor(window, 'localStorage')!;
  Object.defineProperty(window, 'localStorage', {
    configurable: true,
    get: () => {
      throw new Error('blocked');
    },
  });
  try {
    expect(personalStorage()).toBeNull();
  } finally {
    Object.defineProperty(window, 'localStorage', original);
  }
});
