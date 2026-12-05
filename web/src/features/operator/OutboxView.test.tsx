import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { client } from '../../api/client';
import type { OutboxDeadMessage, OutboxDeadPage, OutboxRetried } from '../../api/gen/types.gen';
import { ToastProvider } from '../../components/Toasts';
import i18n from '../../i18n';
import { Outbox } from './OutboxView';

const message = (over: Partial<OutboxDeadMessage> = {}): OutboxDeadMessage => ({
  id: 'm1',
  type: 'email',
  kind: 'hours-decision',
  target: 'mette@havnelab.dk',
  summary: 'Havnelab gets 9 more AI hours this month',
  failure: 'unavailable',
  error: 'SocketException: Connection refused (smtp.mail.ovh.net:587)',
  attempts: 30,
  createdAt: '2026-12-03T22:14:00Z',
  deadAt: '2026-12-04T22:15:00Z',
  deletesAt: '2027-01-02T22:14:00Z',
  ...over,
});

/** A fake operator API: the list, and retry (an unavailable one sends, a rejected one fails again) and delete. */
function fakeApi(items: OutboxDeadMessage[]) {
  const writes: { path: string; body: string }[] = [];
  client.setConfig({
    baseUrl: 'http://test',
    fetch: async (input: RequestInfo | URL) => {
      const req = input as Request;
      const url = new URL(req.url);
      const path = url.pathname.replace('/api/v1/operator', '');
      if (req.method === 'POST') {
        const body = await req.clone().text();
        writes.push({ path, body });
        const ids = (JSON.parse(body) as { ids: string[] }).ids;
        const hit = items.filter((m) => ids.includes(m.id));
        if (path === '/outbox/delete') {
          hit.forEach((m) => items.splice(items.indexOf(m), 1));
          return Response.json({ deleted: hit.length, skipped: 0 });
        }
        const result: OutboxRetried = {
          items: hit.map((m) => (m.failure === 'unavailable' ? { id: m.id, sent: true, failure: null, error: null } : { id: m.id, sent: false, failure: m.failure, error: m.error })),
          skipped: 0,
        };
        hit.filter((m) => m.failure === 'unavailable').forEach((m) => items.splice(items.indexOf(m), 1));
        return Response.json(result);
      }
      if (path === '/outbox') {
        const failure = url.searchParams.get('failure');
        const shown = items.filter((m) => !failure || m.failure === failure);
        const page: OutboxDeadPage = { items: shown, total: items.length, retrying: 2, nextCursor: null };
        return Response.json(page);
      }
      return Response.json({}, { status: 404 });
    },
  });
  return writes;
}

function show() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <ToastProvider>
        <Outbox />
      </ToastProvider>
    </QueryClientProvider>,
  );
}

describe('Outbox', () => {
  afterEach(cleanup);
  beforeEach(async () => {
    await i18n.changeLanguage('en');
  });

  it('retries the selected emails together and says what happened', async () => {
    const writes = fakeApi([
      message(),
      message({ id: 'm2', target: 'anna@havnelab.dk', kind: 'beta-invite', summary: 'Your invite', failure: 'rejected', error: 'SmtpCommandException: 550 User unknown' }),
    ]);
    show();

    expect(await screen.findByText(/2 emails Kupro gave up on/)).toBeTruthy();
    expect(within(screen.getAllByTestId('outbox-row')[1]!).getByText('Address rejected')).toBeTruthy();
    fireEvent.click(screen.getByRole('checkbox', { name: 'Select all' }));
    fireEvent.click(screen.getByRole('button', { name: 'Retry 2' }));

    await waitFor(() => expect(writes).toEqual([{ path: '/outbox/retry', body: '{"ids":["m1","m2"]}' }]));
    expect(await screen.findByText('Sent 1. 1 failed again: Address rejected.')).toBeTruthy();
    await waitFor(() => expect(screen.getAllByTestId('outbox-row')).toHaveLength(1));
  });

  it('shows the full error and advice on a row, never retries an unreadable one, and deletes after confirming', async () => {
    const writes = fakeApi([message({ failure: 'unreadable', attempts: 1, error: 'CryptographicException: The key was not found in the key ring.' })]);
    show();

    const row = await screen.findByTestId('outbox-row');
    expect((within(row).getByRole('button', { name: 'Retry' }) as HTMLButtonElement).disabled).toBe(true);
    fireEvent.click(within(row).getByText('mette@havnelab.dk'));
    expect(screen.getByText('CryptographicException: The key was not found in the key ring.')).toBeTruthy();
    expect(screen.getByText(/can never be sent/)).toBeTruthy();

    fireEvent.click(within(row).getByRole('button', { name: 'Delete' }));
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByText('Hours decision to mette@havnelab.dk')).toBeTruthy();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));

    await waitFor(() => expect(writes).toEqual([{ path: '/outbox/delete', body: '{"ids":["m1"]}' }]));
    expect(await screen.findByText(/Nothing waiting on you/)).toBeTruthy();
  });
});
