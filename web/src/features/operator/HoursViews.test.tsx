import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { client } from '../../api/client';
import type { OperatorAiUsage, OperatorHoursPage, OperatorHoursRequest } from '../../api/gen/types.gen';
import { ToastProvider } from '../../components/Toasts';
import i18n from '../../i18n';
import { AiUsage, HoursRequests } from './HoursViews';

const request = (over: Partial<OperatorHoursRequest> = {}): OperatorHoursRequest => ({
  id: 'r1',
  workspaceName: 'Havnelab',
  workspaceSlug: 'havnelab',
  period: '2026-12-01',
  status: 'open',
  openedAt: '2026-12-17T10:42:00Z',
  askers: [
    { name: 'Mette Krogh', at: '2026-12-17T10:42:00Z', note: 'Planning runs two hours.', viaAgent: false },
    { name: 'Kasper Nielsen', at: '2026-12-17T11:05:00Z', note: null, viaAgent: true },
  ],
  seats: 9,
  hoursIncluded: 18,
  hoursGranted: 0,
  hoursUsed: 18,
  meetingHours: 14.2,
  voiceHours: 3.8,
  reached80At: '2026-12-14T09:00:00Z',
  ranOutAt: '2026-12-17T10:30:00Z',
  meetings: 31,
  grants: [],
  decidedAt: null,
  reply: null,
  months: [
    { period: '2026-10-01', hoursUsed: 0, hoursIncluded: 18 },
    { period: '2026-11-01', hoursUsed: 11.4, hoursIncluded: 18 },
    { period: '2026-12-01', hoursUsed: 18, hoursIncluded: 18 },
  ],
  ...over,
});

const report: OperatorAiUsage = {
  hoursPerSeat: 2,
  euroPerHour: 0.69,
  months: [
    {
      period: '2026-12-01',
      summary: {
        workspaces: 3,
        onKuproHours: 2,
        medianHoursPerSeat: 1.2,
        p90HoursPerSeat: 2,
        ranOut: 1,
        medianRanOutDay: 17,
        kuproEuro: 16.9,
        kuproEuroPerSeat: 0.73,
        requests: 1,
        hoursGranted: 0,
      },
      rows: [
        { name: 'Havnelab', slug: 'havnelab', seats: 9, hoursIncluded: 18, hoursGranted: 0, hoursUsed: 18, meetingHours: 14.2, voiceHours: 3.8, hoursPerSeat: 2, kuproEuro: 12.42, ownKeyHours: 0, reached80At: null, ranOutAt: '2026-12-17T10:30:00Z', requests: 1 },
        { name: 'Grønplan', slug: 'groenplan', seats: 3, hoursIncluded: 6, hoursGranted: 0, hoursUsed: 2.1, meetingHours: 2.1, voiceHours: 0, hoursPerSeat: 0.7, kuproEuro: 1.45, ownKeyHours: 0, reached80At: null, ranOutAt: null, requests: 0 },
        { name: 'Ravnsborg IT', slug: 'ravnsborg', seats: 4, hoursIncluded: 8, hoursGranted: 0, hoursUsed: 0, meetingHours: 0, voiceHours: 0, hoursPerSeat: 0, kuproEuro: 0, ownKeyHours: 9.3, reached80At: null, ranOutAt: null, requests: 0 },
      ],
    },
  ],
};

/** A fake operator API: the queue, grant and decline (which close the request), and the usage report. */
function fakeApi(items: OperatorHoursRequest[]) {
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
        const id = path.split('/')[2];
        const found = items.find((r) => r.id === id)!;
        const hours = path.endsWith('/grant') ? (JSON.parse(body) as { hours: number }).hours : 0;
        Object.assign(found, path.endsWith('/grant')
          ? { status: 'granted', hoursGranted: found.hoursGranted + hours, grants: [...found.grants, { hours, by: 'Olga', at: '2026-12-19T09:00:00Z', note: null }] }
          : { status: 'declined', reply: (JSON.parse(body) as { note: string }).note });
        return Response.json(found);
      }
      if (path === '/hours-requests') {
        const status = url.searchParams.get('status');
        const shown = items.filter((r) => !status || r.status === status);
        const page: OperatorHoursPage = { items: shown, total: shown.length, nextCursor: null, open: items.filter((r) => r.status === 'open').length, medianHoursPerSeat: 1.2, hoursPerSeat: 2 };
        return Response.json(page);
      }
      if (path === '/ai-usage') return Response.json(report);
      return Response.json({}, { status: 404 });
    },
  });
  return writes;
}

function show(view: ReactNode) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <ToastProvider>{view}</ToastProvider>
    </QueryClientProvider>,
  );
}

describe('Hours requests', () => {
  afterEach(cleanup);
  beforeEach(async () => {
    await i18n.changeLanguage('en');
  });

  it('shows the oldest open request with its numbers and grants a preset at once', async () => {
    const writes = fakeApi([request(), request({ id: 'r2', workspaceName: 'Nordlys', workspaceSlug: 'nordlys', askers: request().askers.slice(0, 1) })]);
    show(<HoursRequests />);

    const detail = await screen.findByTestId('hours-detail');
    expect(within(detail).getByText('Havnelab')).toBeTruthy();
    expect(within(detail).getByText('“Planning runs two hours.”')).toBeTruthy();
    expect(within(detail).getByText(/Kasper Nielsen's agent/)).toBeTruthy();
    expect(within(detail).getByRole('img').getAttribute('aria-label')).toContain('Dec: 18h of 18h');
    fireEvent.click(within(detail).getByRole('button', { name: '+50 % · 9h' }));

    await waitFor(() => expect(writes).toEqual([{ path: '/hours-requests/r1/grant', body: '{"hours":9,"grantsSeen":0}' }]));
    // The granted one leaves the open queue; the next one is shown.
    await waitFor(() => expect(within(screen.getByTestId('hours-detail')).getByText('Nordlys')).toBeTruthy());
  });

  it('needs a reply to decline, and other hours go through a dialog', async () => {
    const writes = fakeApi([request()]);
    show(<HoursRequests />);

    fireEvent.click(await screen.findByRole('button', { name: 'Decline…' }));
    const send = screen.getByRole('button', { name: 'Decline and reply' }) as HTMLButtonElement;
    expect(send.disabled).toBe(true);
    fireEvent.change(screen.getByLabelText(/Reply \(required/), { target: { value: 'Not this month.' } });
    fireEvent.click(send);
    await waitFor(() => expect(writes).toEqual([{ path: '/hours-requests/r1/decline', body: '{"note":"Not this month."}' }]));
  });

  it('grants any number of hours with a reply from "Other…"', async () => {
    const writes = fakeApi([request()]);
    show(<HoursRequests />);

    fireEvent.click(await screen.findByRole('button', { name: 'Other…' }));
    fireEvent.change(screen.getByRole('spinbutton'), { target: { value: '4' } });
    fireEvent.change(screen.getByLabelText(/Reply \(optional/), { target: { value: 'Enjoy' } });
    expect(screen.getByText(/Kupro added 4 hours to Havnelab until/)).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Grant hours' }));
    await waitFor(() => expect(writes).toEqual([{ path: '/hours-requests/r1/grant', body: '{"hours":4,"grantsSeen":0,"note":"Enjoy"}' }]));
  });

  it('sends the grants it showed, and on a grant since then says so and shows the request as it is now', async () => {
    const first = { hours: 9, by: 'Olga', at: '2026-12-18T09:00:00Z', note: null };
    const shown = request({ hoursGranted: 9, grants: [first] });
    const writes: string[] = [];
    client.setConfig({
      baseUrl: 'http://test',
      fetch: async (input: RequestInfo | URL) => {
        const req = input as Request;
        const path = new URL(req.url).pathname.replace('/api/v1/operator', '');
        if (req.method === 'POST') {
          writes.push(await req.clone().text());
          // Another operator granted, and the workspace asked again, since this one loaded.
          Object.assign(shown, { hoursGranted: 18, grants: [first, { ...first, at: '2026-12-19T09:00:00Z' }] });
          return Response.json({ code: 'hours_request_changed' }, { status: 409 });
        }
        if (path === '/hours-requests') {
          const page: OperatorHoursPage = { items: [shown], total: 1, nextCursor: null, open: 1, medianHoursPerSeat: 1.2, hoursPerSeat: 2 };
          return Response.json(page);
        }
        return Response.json({}, { status: 404 });
      },
    });
    show(<HoursRequests />);

    fireEvent.click(await screen.findByRole('button', { name: '+50 % · 9h' }));
    await waitFor(() => expect(writes).toEqual(['{"hours":9,"grantsSeen":1}']));
    expect(await screen.findByText('This request has had more hours since you looked. Check it again before adding more.')).toBeTruthy();
    await waitFor(() => expect(within(screen.getByTestId('hours-detail')).getAllByText(/Olga/)).toHaveLength(2));
  });
});

describe('AI usage', () => {
  afterEach(cleanup);
  beforeEach(async () => {
    await i18n.changeLanguage('en');
  });

  it('leads with the month numbers and draws a bar a workspace against the included hours', async () => {
    fakeApi([]);
    show(<AiUsage />);

    const stats = await screen.findByTestId('usage-stats');
    expect(within(stats).getByText('1.2h')).toBeTruthy();
    expect(within(stats).getByText('1 of 2')).toBeTruthy();
    const bars = within(screen.getByTestId('usage-chart')).getAllByRole('img').map((b) => b.getAttribute('aria-label'));
    expect(bars).toEqual(['Havnelab: 2h a seat, Ran out', 'Grønplan: 0.7h a seat, Kupro\'s hours', 'Ravnsborg IT: 2.3h a seat, Own key']);
    expect(screen.getAllByTestId('usage-row')).toHaveLength(3);
  });
});
