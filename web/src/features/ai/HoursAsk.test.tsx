import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { client } from '../../api/client';
import { useMeetingSettings } from '../../api/meetings';
import { getMeetingSettingsQueryKey } from '../../api/gen/@tanstack/react-query.gen';
import type { HoursRequestState, MeetingSettingsResponse, MeetingUsageResponse } from '../../api/gen/types.gen';
import { ToastProvider } from '../../components/Toasts';
import i18n from '../../i18n';
import { VoiceCard } from '../voice/VoiceCard';
import { HoursAsk } from './HoursAsk';

const noop = () => {};
const card = (
  <VoiceCard state={{ kind: 'blocked', code: 'ai_budget_spent' }} variant="card" onApply={noop} onType={noop} onTidy={noop} onClose={noop} workspace="acme" />
);

const usage = (over: Partial<MeetingUsageResponse> = {}): MeetingUsageResponse => ({
  hoursUsed: 10,
  hoursIncluded: 12,
  resetsOn: '2027-01-01',
  spent: false,
  hoursGranted: 0,
  request: null,
  canRequest: true,
  ...over,
});

const state = (over: Partial<HoursRequestState> = {}): HoursRequestState => ({
  status: 'open',
  askedAt: '2026-12-17T10:42:00Z',
  askedBy: 'Mette Krogh',
  askers: 1,
  youAsked: true,
  hoursGranted: 0,
  automatic: false,
  reply: null,
  decidedAt: null,
  ...over,
});

/**
 * A fake API: the meeting settings carry the usage; asking opens the request, as the server does above 80 %, or with
 * `firstGrant` grants 6 hours at once, as for a workspace's first request. A note on a granted request only adds it.
 */
function fakeApi(start: MeetingUsageResponse, firstGrant = false) {
  let current = start;
  const asks: string[] = [];
  client.setConfig({
    baseUrl: 'http://test',
    fetch: async (input: RequestInfo | URL) => {
      const request = input as Request;
      const path = new URL(request.url).pathname.replace('/api/v1/workspaces/acme', '');
      if (request.method === 'POST' && path === '/ai/hours-requests') {
        asks.push(await request.clone().text());
        if (current.request?.status === 'granted') return Response.json(current.request);
        const opened = firstGrant ? state({ status: 'granted', hoursGranted: 6, automatic: true }) : state();
        current = firstGrant
          ? { ...current, canRequest: false, spent: false, hoursGranted: 6, request: opened }
          : { ...current, canRequest: false, request: opened };
        return Response.json(opened);
      }
      if (path === '/meeting-settings') return Response.json({ usage: current });
      return Response.json({}, { status: 404 });
    },
  });
  return asks;
}

/** The ask with live usage; `loaded` marks when the usage is in, so a check that something is absent can wait for it. */
function Live({ place }: { place: 'meeting' | 'voice' | 'settings' }) {
  const { data } = useMeetingSettings('acme');
  return (
    <>
      {data && <span data-testid="loaded" />}
      <HoursAsk workspace="acme" usage={data?.usage} place={place} />
    </>
  );
}

function show(
  place: 'meeting' | 'voice' | 'settings' = 'meeting',
  view = <Live place={place} />,
  qc = new QueryClient({ defaultOptions: { queries: { retry: false } } }),
) {
  render(
    <QueryClientProvider client={qc}>
      <ToastProvider>{view}</ToastProvider>
    </QueryClientProvider>,
  );
}

describe('HoursAsk', () => {
  afterEach(cleanup);
  beforeEach(async () => {
    await i18n.changeLanguage('en');
  });

  it('asks with one click, then takes an optional note in the same place', async () => {
    const asks = fakeApi(usage());
    show();

    fireEvent.click(await screen.findByRole('button', { name: 'Ask Kupro for more hours' }));

    expect(await screen.findByText(/Asked on .* by Mette Krogh\./)).toBeTruthy();
    expect(asks).toEqual(['{}']);
    fireEvent.change(screen.getByLabelText('Anything we should know? (optional)'), { target: { value: 'Planning runs two hours' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add note' }));
    await waitFor(() => expect(asks).toEqual(['{}', '{"note":"Planning runs two hours"}']));
  });

  it('shows nothing below 80 % and no button while a request is pending', async () => {
    fakeApi(usage({ canRequest: false }));
    show();
    await screen.findByTestId('loaded');
    expect(screen.queryByTestId('hours-ask')).toBeNull();
    expect(screen.queryByText(/Asked on/)).toBeNull();
  });

  it('lets someone who did not ask join an open request from Settings', async () => {
    fakeApi(usage({ canRequest: false, request: state({ youAsked: false }) }));
    show('settings');
    expect(await screen.findByRole('button', { name: 'Add me to the request' })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Ask Kupro for more hours' })).toBeNull();
  });

  it('says what Kupro granted, except on the voice card, and quotes a decline', async () => {
    fakeApi(usage({ canRequest: false, hoursGranted: 6, request: state({ status: 'granted', hoursGranted: 6, reply: 'Enjoy' }) }));
    show('meeting');
    expect(await screen.findByText(/Kupro added 6 hours until .*\. “Enjoy”/)).toBeTruthy();
    cleanup();

    show('voice');
    await screen.findByTestId('loaded');
    expect(screen.queryByTestId('hours-granted')).toBeNull();
    cleanup();

    fakeApi(usage({ canRequest: false, spent: true, request: state({ status: 'declined', reply: 'Not this month.' }) }));
    show('voice');
    expect(await screen.findByText("Kupro can't add hours this month: “Not this month.”")).toBeTruthy();
  });

  it('takes the note after a first request granted at once, without asking again', async () => {
    const asks = fakeApi(usage(), true);
    show();

    fireEvent.click(await screen.findByRole('button', { name: 'Ask Kupro for more hours' }));
    expect(await screen.findByText(/Kupro added 6 hours until/)).toBeTruthy();
    fireEvent.change(screen.getByLabelText('Anything we should know? (optional)'), { target: { value: 'Planning runs long' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add note' }));
    await waitFor(() => expect(asks).toEqual(['{}', '{"note":"Planning runs long"}']));
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Add note' })).toBeNull());
  });

  it('on the voice card, says the microphone is back once Kupro adds hours, and still takes the note', async () => {
    const asks = fakeApi(usage({ hoursUsed: 12, spent: true }), true);
    show('voice', card);

    expect(await screen.findByRole('alert')).toHaveTextContent('This month’s AI hours are used up');
    fireEvent.click(await screen.findByRole('button', { name: 'Ask Kupro for more hours' }));
    expect(await screen.findByTestId('hours-back')).toHaveTextContent('the microphone works again');
    expect(screen.queryByRole('alert')).toBeNull();
    fireEvent.change(screen.getByLabelText('Anything we should know? (optional)'), { target: { value: 'Standup' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add note' }));
    await waitFor(() => expect(asks).toEqual(['{}', '{"note":"Standup"}']));
  });

  it('on the voice card, a cached answer from before does not say the microphone is back', async () => {
    fakeApi(usage({ hoursUsed: 12, spent: true }));
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000 } } });
    qc.setQueryData(getMeetingSettingsQueryKey({ path: { workspace: 'acme' } }), { usage: usage() } as MeetingSettingsResponse);
    show('voice', card, qc);

    expect(screen.queryByTestId('hours-back')).toBeNull();
    // The card fetches again on opening; the fresh answer says the hours are still used up.
    await waitFor(() => expect(qc.isFetching()).toBe(0));
    expect(qc.getQueryData<MeetingSettingsResponse>(getMeetingSettingsQueryKey({ path: { workspace: 'acme' } }))?.usage?.spent).toBe(true);
    expect(screen.getByRole('alert')).toHaveTextContent('This month’s AI hours are used up');
    expect(screen.queryByTestId('hours-back')).toBeNull();
    expect(screen.getByRole('button', { name: 'Ask Kupro for more hours' })).toBeTruthy();
  });

  it('on the voice card, hours added while the limit for today is reached say tomorrow, not next month', async () => {
    fakeApi(usage({ hoursUsed: 12, hoursGranted: 6, spent: true, dailyLimit: true }));
    show('voice', card);

    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('works again tomorrow'));
    expect(screen.queryByTestId('hours-back')).toBeNull();
  });

  it('on the voice card, a failed refresh does not say the microphone is back from a cached answer', async () => {
    const fetched: string[] = [];
    client.setConfig({
      baseUrl: 'http://test',
      fetch: async (input: RequestInfo | URL) => {
        fetched.push(new URL((input as Request).url).pathname);
        return Response.json({ title: 'Unavailable' }, { status: 503 });
      },
    });
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000 } } });
    const key = getMeetingSettingsQueryKey({ path: { workspace: 'acme' } });
    qc.setQueryData(key, { usage: usage() } as MeetingSettingsResponse);
    show('voice', card, qc);

    await waitFor(() => expect(qc.getQueryState(key)?.status).toBe('error'));
    expect(fetched).toContain('/api/v1/workspaces/acme/meeting-settings');
    expect(qc.getQueryData<MeetingSettingsResponse>(key)?.usage?.spent).toBe(false);
    expect(screen.queryByTestId('hours-back')).toBeNull();
    expect(screen.getByRole('alert')).toHaveTextContent('This month’s AI hours are used up');
  });
});
