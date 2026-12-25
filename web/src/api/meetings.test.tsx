import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { ToastProvider } from '../components/Toasts';
import i18n from '../i18n';
import { client } from './client';
import { useUndo } from './meetings';

const proposal = (key: string | null, operation = 'createIssue') => ({ id: 'p1', operation, status: 'undone', issue: key ? { key, title: 'T' } : null });

function Undo() {
  const { undo, undoAll } = useUndo('acme', 'm1');
  return (
    <>
      <button onClick={() => undo('p1')}>one</button>
      <button onClick={undoAll}>all</button>
    </>
  );
}

describe('Undoing a new issue from a meeting', () => {
  let answer: unknown;
  let sent: string[];

  beforeEach(async () => {
    await i18n.changeLanguage('en');
    sent = [];
    client.setConfig({
      baseUrl: 'http://test',
      fetch: async (input: RequestInfo | URL) => {
        sent.push(new URL((input as Request).url).pathname);
        return Response.json(answer);
      },
    });
    render(
      <QueryClientProvider client={new QueryClient()}>
        <ToastProvider>
          <Undo />
        </ToastProvider>
      </QueryClientProvider>,
    );
  });
  afterEach(cleanup);

  it('says so when the issue was canceled instead of deleted', async () => {
    answer = proposal('KUP-12');
    fireEvent.click(screen.getByText('one'));

    expect(await screen.findByText('KUP-12 was changed since, so it was canceled instead of deleted.')).toBeInTheDocument();
  });

  it('names only canceled new issues after undoing the whole meeting', async () => {
    answer = [{ proposal: proposal('KUP-13') }, { proposal: proposal(null) }, { proposal: proposal('KUP-1', 'state') }];
    fireEvent.click(screen.getByText('all'));

    expect(await screen.findByText(/^KUP-13 was changed since/)).toBeInTheDocument();
    expect(screen.queryByText(/^KUP-1 was changed since/)).not.toBeInTheDocument();
  });

  it('says nothing when the issue is gone', async () => {
    answer = proposal(null);
    fireEvent.click(screen.getByText('one'));

    await waitFor(() => expect(sent).toHaveLength(1));
    await new Promise((r) => setTimeout(r, 50));
    expect(screen.queryByText(/canceled instead/)).not.toBeInTheDocument();
  });
});
