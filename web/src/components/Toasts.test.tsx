import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import '../i18n';
import { ToastProvider, useToast } from './Toasts';

function Trigger({ run }: { run(): void }) {
  const toast = useToast();
  return (
    <button type="button" onClick={() => toast.info('Changed KUP-12', [{ label: 'Undo', run: vi.fn() }, { label: 'Ask first', run }])}>
      go
    </button>
  );
}

describe('Toasts', () => {
  afterEach(cleanup);

  it('shows every action and runs the one pressed', () => {
    const run = vi.fn();
    render(
      <ToastProvider>
        <Trigger run={run} />
      </ToastProvider>,
    );
    fireEvent.click(screen.getByRole('button', { name: 'go' }));

    expect(screen.getByRole('button', { name: 'Undo' })).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Ask first' }));
    expect(run).toHaveBeenCalledOnce();
    expect(screen.queryByText('Changed KUP-12')).toBeNull();
  });
});
