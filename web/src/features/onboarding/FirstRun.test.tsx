import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { client } from '../../api/client';
import type { MeResponse } from '../../api/gen/types.gen';
import { ToastProvider } from '../../components/Toasts';
import i18n from '../../i18n';
import { FirstRun } from './FirstRun';

const me = (over: Partial<MeResponse> = {}): MeResponse => ({
  id: 'u1',
  email: 'mette@fjord.dk',
  displayName: 'Mette',
  locale: 'en',
  timeZone: 'Europe/Copenhagen',
  agent: null,
  voiceButton: 'topBar',
  voiceAutoApply: false,
  onboarded: false,
  ...over,
});

/** A fake API: GET /me and the workspace, and PATCH /me recording what was sent. */
function fakeApi(profile: MeResponse) {
  const patches: Record<string, unknown>[] = [];
  client.setConfig({
    baseUrl: 'http://test',
    fetch: async (input: RequestInfo | URL) => {
      const request = input as Request;
      const path = new URL(request.url).pathname;
      if (path === '/api/v1/me' && request.method === 'PATCH') {
        const body = JSON.parse(await request.clone().text()) as Partial<MeResponse>;
        patches.push(body);
        Object.assign(profile, body);
        return Response.json(profile);
      }
      if (path === '/api/v1/me') return Response.json(profile);
      if (path === '/api/v1/workspaces/fjord') return Response.json({ id: 'w1', slug: 'fjord', name: 'Fjord Logistik' });
      return Response.json({}, { status: 404 });
    },
  });
  return patches;
}

function show() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <ToastProvider>
        <FirstRun workspace="fjord" />
      </ToastProvider>
    </QueryClientProvider>,
  );
}

describe('FirstRun', () => {
  beforeEach(() => void i18n.changeLanguage('en'));
  afterEach(cleanup);

  it('asks once, and yes picks the thumb button', async () => {
    const patches = fakeApi(me());
    show();

    expect(await screen.findByRole('dialog', { name: 'Do you want to talk to Kupro?' })).toBeInTheDocument();
    expect(await screen.findByText('Welcome to Fjord Logistik, Mette · 1 question')).toBeInTheDocument();
    const go = screen.getByRole('button', { name: 'Continue' });
    expect(go).toBeDisabled();

    fireEvent.click(screen.getByRole('radio', { name: /Yes, a big talk button/ }));
    fireEvent.click(go);

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(patches).toEqual([{ voiceButton: 'thumb', onboarded: true }]);
    expect(screen.getByText(/Voice is on: the round button/)).toBeInTheDocument();
  });

  it('skip only marks it answered, leaving the button as it is', async () => {
    const patches = fakeApi(me());
    show();

    fireEvent.click(await screen.findByRole('button', { name: 'Skip' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(patches).toEqual([{ onboarded: true }]);
  });

  it('never shows to someone who answered, or to an agent', async () => {
    for (const profile of [me({ onboarded: true }), me({ agent: 'triage-bot' })]) {
      fakeApi(profile);
      show();
      await waitFor(() => expect(screen.queryByText('Do you want to talk to Kupro?')).not.toBeInTheDocument());
      cleanup();
    }
  });
});
