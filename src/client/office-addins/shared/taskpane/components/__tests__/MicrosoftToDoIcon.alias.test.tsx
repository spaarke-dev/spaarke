/**
 * #3102: the pane's Microsoft To Do mark is the ONE shared icon, reached by exact-path alias — not a local copy.
 * The local file is gone; this pins that the specifier resolves to the shared library's source, and that the shared
 * icon still honours the props `shared/types/spaarke-microsoft-todo-icon.d.ts` declares.
 */
import { render } from '@testing-library/react';
import { MicrosoftToDoIcon } from '@spaarke/ui-components/microsoft-todo-icon';

describe('MicrosoftToDoIcon (shared, by exact alias)', () => {
  it('resolves to the shared Spaarke.UI.Components icon source, not a copy in this package', () => {
    expect(require.resolve('@spaarke/ui-components/microsoft-todo-icon').replace(/\\/g, '/')).toMatch(
      /\/shared\/Spaarke\.UI\.Components\/src\/icons\/MicrosoftToDoIcon\.tsx$/
    );
  });

  it('renders the check mark at the requested size, decorative, and inherits the text colour unless active', () => {
    const { container } = render(<MicrosoftToDoIcon size={24} className="todo-mark" />);
    const svg = container.querySelector('svg');
    expect(svg).not.toBeNull();
    expect(svg).toHaveAttribute('width', '24');
    expect(svg).toHaveAttribute('height', '24');
    expect(svg).toHaveAttribute('aria-hidden', 'true');
    expect(svg).toHaveClass('todo-mark');
    const fills = Array.from(container.querySelectorAll('path')).map(p => p.getAttribute('fill'));
    expect(fills).toEqual(['currentColor', 'currentColor']);
  });

  it('uses the brand colour when active', () => {
    const { container } = render(<MicrosoftToDoIcon active />);
    const fills = Array.from(container.querySelectorAll('path')).map(p => p.getAttribute('fill'));
    expect(fills).toHaveLength(2);
    expect(fills.every(f => f !== 'currentColor')).toBe(true);
  });
});
