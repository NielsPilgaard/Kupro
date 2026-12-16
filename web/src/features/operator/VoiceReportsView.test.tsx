import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { client } from '../../api/client';
import type { OperatorVoiceReport, OperatorVoiceReportDetail } from '../../api/gen/types.gen';
import { ToastProvider } from '../../components/Toasts';
import i18n from '../../i18n';
import { VoiceReports } from './VoiceReportsView';

const row = (over: Partial<OperatorVoiceReport> = {}): OperatorVoiceReport => ({
  id: 'r1',
  trigger: 'notUnderstood',
  status: 'new',
  language: 'da',
  audioSeconds: 3.2,
  corpusCase: false,
  sentAt: '2026-12-07T09:12:00Z',
  daysLeft: 6,
  ...over,
});

function fakeApi(items: OperatorVoiceReport[]) {
  const calls: { call: string; body?: unknown }[] = [];
  client.setConfig({
    baseUrl: 'http://test',
    fetch: async (input: RequestInfo | URL) => {
      const req = input as Request;
      const url = new URL(req.url);
      const path = url.pathname.replace('/api/v1/operator/voice-reports', '');
      const body = req.method === 'PATCH' ? await req.json() : undefined;
      calls.push({ call: `${req.method} ${path}${url.search}`, body });
      if (path === '') {
        const status = url.searchParams.get('status');
        const shown = items.filter((r) => !status || r.status === status);
        return Response.json({ items: shown, total: shown.length, nextCursor: null });
      }
      if (path === '/summary') return Response.json({ new: 1, fixing: 1, closed: 0, corpusCases: 1, oldestNewDaysLeft: 6 });
      if (path.endsWith('/audio')) return new Response(new Blob(['RIFF']), { headers: { 'Content-Type': 'audio/wav' } });
      const r = items.find((x) => `/${x.id}` === path)!;
      if (req.method === 'PATCH') {
        Object.assign(r, body);
        return Response.json(r);
      }
      const closed = r.status === 'closed';
      const detail: OperatorVoiceReportDetail = {
        report: r,
        content: closed
          ? null
          : { transcript: 'sæt print lapper i næste spring', reading: { kind: 'none', reason: 'notUnderstood', view: null, extractor: 'model', operations: null }, note: null, route: '/w/$workspace/issues', button: 'thumb', browser: 'Chrome 141', os: 'Android', appVersion: 'abc1234', latencyMs: 840 },
        operatorNote: null,
      };
      return Response.json(detail);
    },
  });
  return calls;
}

function show() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <ToastProvider>
        <VoiceReports />
      </ToastProvider>
    </QueryClientProvider>,
  );
}

describe('Operator → Voice reports (task 059, prototype 05)', () => {
  beforeEach(() => {
    void i18n.changeLanguage('en');
    URL.createObjectURL = vi.fn(() => 'blob:recording');
    URL.revokeObjectURL = vi.fn();
  });
  afterEach(cleanup);

  it('opens a report without listening; the recording loads only on Listen', async () => {
    const calls = fakeApi([row(), row({ id: 'r2', trigger: 'undone', status: 'fixing', corpusCase: true, daysLeft: 20 })]);
    show();
    const rows = await screen.findAllByTestId('voice-report-row');
    expect(rows[0]!).toHaveTextContent('6 days');
    fireEvent.click(rows[0]!);
    expect(await screen.findByText('“sæt print lapper i næste spring”')).toBeInTheDocument();
    expect(screen.getByText(/Chrome 141, Android/)).toBeInTheDocument();
    expect(calls.some((c) => c.call.includes('/audio'))).toBe(false);
    fireEvent.click(screen.getByRole('button', { name: /Listen/ }));
    expect(await screen.findByLabelText('The recording')).toBeInTheDocument();
    expect(calls.filter((c) => c.call.includes('/audio'))).toHaveLength(1);
  });

  it('fetches the report again on every opening, so each one is logged', async () => {
    const calls = fakeApi([row(), row({ id: 'r2' })]);
    show();
    const rows = await screen.findAllByTestId('voice-report-row');
    const opened = (id: string) => calls.filter((c) => c.call === `GET /${id}`).length;
    fireEvent.click(rows[0]!);
    await vi.waitFor(() => expect(opened('r1')).toBe(1));
    await screen.findByText('“sæt print lapper i næste spring”');
    fireEvent.click(rows[1]!);
    await vi.waitFor(() => expect(opened('r2')).toBe(1));
    fireEvent.click(rows[0]!);
    await vi.waitFor(() => expect(opened('r1')).toBe(2));
  });

  it('closing asks first, then deletes the recording and the text', async () => {
    const calls = fakeApi([row()]);
    show();
    fireEvent.click(await screen.findByTestId('voice-report-row'));
    fireEvent.click(await screen.findByRole('button', { name: 'Close report' }));
    expect(calls.some((c) => c.call.startsWith('PATCH'))).toBe(false);
    fireEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Yes, delete them' }));
    expect(await screen.findByText('Closed: the recording and the text are deleted.')).toBeInTheDocument();
    expect(calls.find((c) => c.call.startsWith('PATCH'))?.body).toEqual({ status: 'closed' });
  });

  it('marks a corpus case and filters by status', async () => {
    const calls = fakeApi([row(), row({ id: 'r2', status: 'fixing' })]);
    show();
    fireEvent.click((await screen.findAllByTestId('voice-report-row'))[0]!);
    fireEvent.click(await screen.findByRole('checkbox', { name: 'Rewritten as a test in the corpus' }));
    await vi.waitFor(() => expect(calls.find((c) => c.call.startsWith('PATCH'))?.body).toEqual({ corpusCase: true }));
    fireEvent.click(screen.getByRole('button', { name: /Being fixed/ }));
    await vi.waitFor(() => expect(screen.getAllByTestId('voice-report-row')).toHaveLength(1));
    expect(calls.some((c) => c.call.includes('status=fixing'))).toBe(true);
  });
});
