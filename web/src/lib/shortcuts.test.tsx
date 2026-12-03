import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { useShortcuts } from './shortcuts';

function Page({ enter, j }: { enter(): void; j(): void }) {
  useShortcuts({ enter, j });
  return (
    <>
      <button type="button">Save</button>
      <a href="#x">Docs</a>
      <button type="button" data-key="KUP-1">
        KUP-1
      </button>
      <div tabIndex={-1}>Pane</div>
    </>
  );
}

describe('useShortcuts', () => {
  afterEach(cleanup);

  it('leaves Enter to a focused button or link, so its click still happens', () => {
    const enter = vi.fn();
    render(<Page enter={enter} j={vi.fn()} />);
    for (const target of [screen.getByRole('button', { name: 'Save' }), screen.getByRole('link', { name: 'Docs' })]) {
      const event = fireEvent.keyDown(target, { key: 'Enter' });
      expect(event).toBe(true); // not default-prevented
    }
    expect(enter).not.toHaveBeenCalled();
  });

  it('still takes Enter on an issue row and elsewhere on the page: it opens the active row', () => {
    const enter = vi.fn();
    render(<Page enter={enter} j={vi.fn()} />);
    expect(fireEvent.keyDown(screen.getByRole('button', { name: 'KUP-1' }), { key: 'Enter' })).toBe(false);
    expect(fireEvent.keyDown(screen.getByText('Pane'), { key: 'Enter' })).toBe(false);
    expect(enter).toHaveBeenCalledTimes(2);
  });

  it('keeps single-key shortcuts on a focused button', () => {
    const j = vi.fn();
    render(<Page enter={vi.fn()} j={j} />);
    fireEvent.keyDown(screen.getByRole('button', { name: 'Save' }), { key: 'j' });
    expect(j).toHaveBeenCalledOnce();
  });
});
