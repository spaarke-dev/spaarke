/**
 * SprkChatMessage — the elements of an answer while it is written, when it is finished and when it is opened again, with the real
 * parser and DOMPurify: pictures and other elements are text in every state.
 */

import * as React from 'react';
import { render } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { OTHER_ELEMENTS, PICTURES_IN_A_LINK, requestsDuring } from '../../../services/__tests__/modelTextSamples';
import { SprkChatMessage } from '../SprkChatMessage';
import type { IChatMessage, ICitation } from '../types';

const CITATIONS: ICitation[] = [{ id: 1, source: 'Lease.pdf', excerpt: 'The term.' }];

type State = Pick<React.ComponentProps<typeof SprkChatMessage>, 'message' | 'isStreaming' | 'citations'>;
const answer = (content: string, responseType?: string, data: object = {}): IChatMessage =>
  ({
    role: 'Assistant',
    content,
    timestamp: '',
    ...(responseType ? { metadata: { responseType, data } } : {}),
  }) as unknown as IChatMessage;

const sources = [{ index: 1, title: 'Lease.pdf', documentId: 'doc-1' }];

/** Every way in which the chat shows the text of an answer. */
const STATES: ReadonlyArray<readonly [name: string, state: (text: string) => State]> = [
  ['while it is written', text => ({ message: answer(text), isStreaming: true })],
  ['while it is written, with citations', text => ({ message: answer(text), isStreaming: true, citations: CITATIONS })],
  ['finished', text => ({ message: answer(text) })],
  ['finished, with citations', text => ({ message: answer(`${text}\n\n[1]`), citations: CITATIONS })],
  ['as a text card', text => ({ message: answer('', 'markdown', { text }) })],
  [
    'as a citations card',
    text => ({ message: answer('', 'citations', { text: `${text}\n\n[1]`, citations: sources }) }),
  ],
  ['as a changes card', text => ({ message: answer('', 'diff', { summary: text, proposedText: '' }) })],
  [
    'as a confirmation card',
    text => ({ message: answer('', 'action_confirmation', { actionName: 'A', status: 'success', summary: text }) }),
  ],
];

const page = (state: State, id: string): React.ReactElement => (
  <FluentProvider theme={webLightTheme}>
    <SprkChatMessage key={id} {...state} />
  </FluentProvider>
);

const SAMPLES = [
  ...OTHER_ELEMENTS,
  ...PICTURES_IN_A_LINK.map(([name, ...rest]) => [`${name} in a link`, ...rest] as const),
];

describe.each(SAMPLES)('an answer with %s', (_name, text, reads) => {
  it('requests nothing at any length, in any state', () => {
    const requests = requestsDuring(look => {
      const { rerender, unmount } = render(page({ message: answer(''), isStreaming: true }, 'live'));
      for (let length = 1; length <= text.length; length += 1) {
        for (const [name, state] of STATES) {
          // 'live' is one message from its first character on; the cards are messages of their own.
          rerender(page(state(text.slice(0, length)), name.startsWith('as') ? name : 'live'));
          look();
        }
      }
      unmount();
      // Opened again: a new message with the whole text.
      for (const [, state] of STATES) render(page(state(text), 'restored')).unmount();
    });
    expect(requests).toEqual([]);
  });

  it.each(STATES.filter(([name]) => name !== 'finished, with citations' && !name.startsWith('while')))(
    'reads as text %s',
    (_state, state) => {
      const { container } = render(page(state(text), 'restored'));
      expect(container.textContent).toContain(reads);
    }
  );
});

describe('an answer with citations', () => {
  const citations = (text: string): HTMLElement =>
    render(page({ message: answer('', 'citations', { text, citations: sources }) }, 'card')).container;

  it('marks [1] in the text, also beside a picture', () => {
    const container = citations('The term ![Plan](https://example.com/a.png) is five years [1] and [7].');
    expect(Array.from(container.querySelectorAll('sup'), ({ textContent }) => textContent)).toEqual(['[1]']);
    expect(container.textContent).toContain('The term Plan (https://example.com/a.png) is five years [1] and [7].');
  });

  it('leaves [1] in the address and the title of a link as it is', () => {
    const text = '<a href="https://example.com/[1]" title="[1] <img src=https://example.com/a.png>">Page</a>';
    expect(requestsDuring(() => void citations(text))).toEqual([]);
    const link = citations(text).querySelector('a');
    expect(link?.getAttribute('href')).toBe('https://example.com/[1]');
    expect(link?.title).toBe('[1] <img src=https://example.com/a.png>');
    expect(link?.textContent).toBe('Page');
  });
});
