import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { client } from '../../api/client';
import type { MyVoiceReport, MyVoiceReportDetail } from '../../api/gen/types.gen';
import i18n from '../../i18n';
import { SentReports } from './SentReports';

const report = (over: Partial<MyVoiceReport> = {}): MyVoiceReport => ({
  id: 'r1',
  workspace: 'Fjord Labs',
  trigger: 'notUnderstood',
  status: 'new',
  language: 'en',
  audioSeconds: 3.2,
  sentAt: '2026-12-14T09:12:00Z',
  deletesBy: '2027-01-13T09:12:00Z',
  ...over,
});

function fakeApi(items: MyVoiceReport[]) {
  const calls: string[] = [];
  client.setConfig({
    baseUrl: 'http://test',
    fetch: async (input: RequestInfo | URL) => {
      const req = input as Request;
      const path = new URL(req.url).pathname;
      calls.push(`${req.method} ${path}`);
      if (path === '/api/v1/me/voice-reports') return Response.json({ items, nextCursor: null });
      const id = path.split('/')[5];
      if (req.method === 'DELETE') {
        items.splice(items.findIndex((r) => r.id === id), 1);
        return new Response(null, { status: 204 });
      }
      if (path.endsWith('/audio')) return new Response(new Blob(['RIFF']), { headers: { 'Content-Type': 'audio/wav' } });
      const detail: MyVoiceReportDetail = {
        report: items.find((r) => r.id === id)!,
        content: { transcript: 'but print labels in the next spring', reading: null, note: 'Put Print labels in the next sprint', route: '/w/$workspace/issues', button: 'topBar', browser: 'Firefox 140', os: 'Windows', appVersion: null, latencyMs: 840 },
      };
      return Response.json(detail);
    },
  });
  return calls;
}

function show(offered = true) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <SentReports offered={offered} />
    </QueryClientProvider>,
  );
}

describe('Recordings you sent (task 059, prototype 04)', () => {
  beforeEach(() => {
    void i18n.changeLanguage('en');
    URL.createObjectURL = vi.fn(() => 'blob:recording');
    URL.revokeObjectURL = vi.fn();
  });
  afterEach(cleanup);

  it('shows what was sent, and plays the recording only when asked', async () => {
    const calls = fakeApi([report(), report({ id: 'r2', trigger: 'undone', status: 'closed', audioSeconds: null })]);
    show();
    const rows = await screen.findAllByTestId('voice-report-mine');
    expect(rows[0]!).toHaveTextContent('Not understood');
    expect(rows[0]!).toHaveTextContent('Not reviewed yet');
    // A closed one is already deleted: nothing to show or delete.
    expect(within(rows[1]!).queryByRole('button')).toBeNull();

    fireEvent.click(within(rows[0]!).getByRole('button', { name: 'Show' }));
    expect(await screen.findByText('“but print labels in the next spring”')).toBeInTheDocument();
    expect(calls.some((c) => c.endsWith('/audio'))).toBe(false);
    fireEvent.click(screen.getByRole('button', { name: /Listen/ }));
    expect(await screen.findByLabelText('The recording')).toBeInTheDocument();
  });

  it('deletes after a confirm, and says it is gone', async () => {
    const calls = fakeApi([report()]);
    show();
    fireEvent.click(await screen.findByRole('button', { name: 'Delete' }));
    expect(calls.filter((c) => c.startsWith('DELETE'))).toHaveLength(0);
    fireEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText('Deleted: the recording and the text are gone.')).toBeInTheDocument();
    expect(calls).toContain('DELETE /api/v1/me/voice-reports/r1');
    expect(await screen.findByText('You haven’t sent anything.')).toBeInTheDocument();
  });

  it('stays hidden where reports aren’t offered and nothing was sent', async () => {
    const calls = fakeApi([]);
    show(false);
    await vi.waitFor(() => expect(calls).toContain('GET /api/v1/me/voice-reports'));
    expect(screen.queryByText('Recordings you sent')).toBeNull();
  });
});
