import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { client } from '../../api/gen/client.gen';
import '../../i18n';
import { FeedbackEmailsPage } from './FeedbackEmailsPage';

const search = vi.hoisted(() => ({ current: {} as { token?: string } }));
vi.mock('@tanstack/react-router', async (original) => ({ ...(await original<object>()), useSearch: () => search.current }));

function show(step: 'confirm' | 'stop', answer: () => Response, token: string | undefined = 'tok') {
  search.current = { token };
  const sent: { path: string; body: unknown }[] = [];
  client.setConfig({
    baseUrl: 'http://test',
    fetch: async (input: RequestInfo | URL) => {
      const request = input as Request;
      sent.push({ path: new URL(request.url).pathname, body: await request.json() });
      return answer();
    },
  });
  render(
    <QueryClientProvider client={new QueryClient()}>
      <FeedbackEmailsPage step={step} />
    </QueryClientProvider>,
  );
  return sent;
}

describe('FeedbackEmailsPage', () => {
  afterEach(cleanup);

  it.each([
    ['confirm', 'Yes, email me', "You'll hear from us"],
    ['stop', 'Stop the emails', 'The emails have stopped'],
  ] as const)('%s waits for the button, as mail scanners open links, then says it is done', async (step, button, done) => {
    const sent = show(step, () => new Response(null, { status: 204 }));
    expect(sent).toEqual([]);
    fireEvent.click(screen.getByRole('button', { name: button }));
    expect(await screen.findByRole('heading', { name: done })).toBeInTheDocument();
    expect(sent).toEqual([{ path: `/api/v1/feedback/emails/${step}`, body: { token: 'tok' } }]);
    expect(screen.queryByRole('button')).toBeNull();
  });

  it.each([
    ['confirm', 'Yes, email me about reports', "You'll get the reports"],
    ['stop', 'Stop the emails', 'The emails have stopped'],
  ] as const)("speaks of a site's reports when the %s link came from a notification email", async (step, button, done) => {
    const sent = show(step, () => new Response(null, { status: 204 }), 'n.tok');
    expect(screen.getByRole('heading', { name: step === 'confirm' ? 'Get emails about new reports?' : 'Stop emails about new reports?' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: button }));
    expect(await screen.findByRole('heading', { name: done })).toBeInTheDocument();
    expect(sent).toEqual([{ path: `/api/v1/feedback/emails/${step}`, body: { token: 'n.tok' } }]);
  });

  it('says when the link is too old', async () => {
    show('confirm', () => Response.json({ code: 'link_invalid' }, { status: 404 }));
    fireEvent.click(screen.getByRole('button', { name: 'Yes, email me' }));
    expect(await screen.findByRole('heading', { name: "This link doesn't work any more" })).toBeInTheDocument();
  });

  it('says when the link has no token', () => {
    show('stop', () => new Response(null, { status: 204 }), '');
    expect(screen.getByRole('heading', { name: "This link doesn't work" })).toBeInTheDocument();
    expect(screen.queryByRole('button')).toBeNull();
  });

  it('keeps the button when Kupro could not be reached', async () => {
    show('stop', () => Response.json({}, { status: 503 }));
    fireEvent.click(screen.getByRole('button', { name: 'Stop the emails' }));
    expect(await screen.findByRole('alert')).toHaveTextContent("That didn't work. Try again.");
    expect(screen.getByRole('button', { name: 'Stop the emails' })).toBeEnabled();
  });
});
