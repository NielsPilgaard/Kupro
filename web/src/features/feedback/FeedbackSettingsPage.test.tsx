import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { client } from '../../api/client';
import type { FeedbackKeyResponse, WorkspaceResponse } from '../../api/gen/types.gen';
import { UiProvider } from '../../app/UiContext';
import { ToastProvider } from '../../components/Toasts';
import i18n from '../../i18n';
import { FeedbackSettingsPage } from './FeedbackSettingsPage';
import { darkTextOn, embedLine, errorText, guideLink, npmSnippet, siteOf } from './feedbackKeys';
import { InstallGuidePage } from './InstallGuidePage';

const route = vi.hoisted(() => ({ key: 'kfb_pub_guideguideguideguideguid' }));

vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  useParams: () => ({ workspace: 'acme', key: route.key }),
  useSearch: () => ({ site: 'kupro.dk' }),
  Link: ({ children }: { children: ReactNode }) => <a href="/">{children}</a>,
  Navigate: ({ to }: { to: string }) => <p data-testid="redirect">{to}</p>,
}));

const workspace = (role: WorkspaceResponse['role']): WorkspaceResponse => ({
  id: 'w1',
  slug: 'acme',
  name: 'Acme',
  hoursPerWeek: 37,
  role,
  seats: 6,
  guests: 0,
  guestLimit: 30,
  canManageBilling: role === 'owner',
  timeRegistration: false,
});

const feedbackKey = (over: Partial<FeedbackKeyResponse> = {}): FeedbackKeyResponse => ({
  id: 'k1',
  name: 'skoleoverblikket.dk',
  key: 'kfb_pub_abcdefghijklmnopqrst3fa1',
  project: 'SKOLE',
  origins: ['https://skoleoverblikket.dk'],
  appearance: { trigger: 'floating', position: 'bottomRight', buttonText: null, accent: null },
  createdAt: '2026-12-18T10:00:00Z',
  lastUsedAt: null,
  revokedAt: null,
  lastSeenAt: null,
  statusEmails: true,
  ...over,
});

const live = (over: Partial<FeedbackKeyResponse> = {}) => feedbackKey({ lastSeenAt: '2026-12-19T09:00:00Z', ...over });

type Write = { method: string; path: string; body: unknown };

/** A fake API: the workspace, its projects and its feedback keys, which POST, PATCH and DELETE change. */
function fakeApi(info: WorkspaceResponse, keys: FeedbackKeyResponse[]) {
  const writes: Write[] = [];
  const reads: string[] = [];
  client.setConfig({
    baseUrl: 'http://test',
    fetch: async (input: RequestInfo | URL) => {
      const request = input as Request;
      const path = new URL(request.url).pathname.replace('/api/v1/workspaces/acme', '');
      if (request.method === 'GET') {
        reads.push(path);
        if (path === '') return Response.json(info);
        if (path === '/projects')
          return Response.json([
            { id: 'p1', key: 'WEB', name: 'Website' },
            { id: 'p2', key: 'SKOLE', name: 'Skole' },
          ]);
        if (path === '/feedback/keys') return Response.json(keys);
        return Response.json([]);
      }
      const text = await request.clone().text();
      const body: unknown = text ? JSON.parse(text) : null;
      writes.push({ method: request.method, path, body });
      if (request.method === 'POST' && path === '/feedback/keys') {
        const sent = body as { name: string; project: string; origins: string[] };
        if (sent.origins.some((o) => o.startsWith('ftp:'))) return Response.json({ code: 'origin_invalid' }, { status: 400 });
        const made = feedbackKey({
          id: 'k9',
          name: sent.name,
          project: sent.project,
          origins: sent.origins.map((o) => (o.includes('://') ? o : `https://${o}`)),
          key: 'kfb_pub_NEWNEWNEWNEWNEWNEWNEWe41c',
        });
        keys.unshift(made);
        return Response.json(made, { status: 201 });
      }
      if (request.method === 'POST' && path === '/projects') {
        const sent = body as { key: string; name: string };
        return Response.json({ id: 'p9', ...sent }, { status: 201 });
      }
      if (request.method === 'DELETE') {
        keys.find((x) => path.endsWith(x.id))!.revokedAt = '2026-12-19T09:00:00Z';
        return new Response(null, { status: 204 });
      }
      if (request.method === 'PATCH') return Response.json(keys[0]);
      return Response.json({}, { status: 404 });
    },
  });
  return { writes, reads };
}

function show(page: ReactNode = <FeedbackSettingsPage />) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <ToastProvider>
        <UiProvider>{page}</UiProvider>
      </ToastProvider>
    </QueryClientProvider>,
  );
}

/** The overview, then the site's page on one of its tabs. */
async function openSite(name: string, tab?: string) {
  fireEvent.click(await screen.findByRole('button', { name: new RegExp(`^${name.replace('.', '\\.')}`) }));
  if (tab) fireEvent.click(await screen.findByRole('tab', { name: tab }));
}

/** The page's text as a feedback report's masked copy leaves it readable. */
function unmaskedText() {
  const copy = document.body.cloneNode(true) as HTMLElement;
  copy.querySelectorAll('[data-sensitive]').forEach((el) => el.remove());
  return copy.textContent;
}

window.matchMedia = () => ({ matches: false, addEventListener: () => {}, removeEventListener: () => {} }) as unknown as MediaQueryList;

describe('feedbackKeys', () => {
  it('puts this Kupro and the key in the one line and the npm code', () => {
    expect(embedLine('https://app.kupro.dk', 'kfb_pub_x')).toBe('<script src="https://app.kupro.dk/feedback/embed.js" data-key="kfb_pub_x" async></script>');
    expect(npmSnippet('https://app.kupro.dk', 'kfb_pub_x')).toContain(
      "createFeedback({ endpoint: 'https://app.kupro.dk/api/v1/feedback', key: 'kfb_pub_x' });",
    );
  });

  it('links the guide with the key and the site', () => {
    expect(guideLink('https://app.kupro.dk', 'kfb_pub_x', 'shop.dk')).toBe('https://app.kupro.dk/install/kfb_pub_x?site=shop.dk');
  });

  it('names a site by its first address, without https', () => {
    expect(siteOf(['https://kupro.dk', 'https://www.kupro.dk'], 'Website')).toBe('kupro.dk');
    expect(siteOf(['http://localhost:5173'], 'Website')).toBe('http://localhost:5173');
    expect(siteOf([], 'Website')).toBe('Website');
  });

  it('puts dark text on a light button and light text on a dark one', () => {
    expect(darkTextOn('#f7e463')).toBe(true);
    expect(darkTextOn('#16201d')).toBe(false);
    // Black would win here, the widget's ink doesn't.
    expect(darkTextOn('#777777')).toBe(false);
  });

  it('names a known error and falls back for the rest', () => {
    const t = i18n.getFixedT('en');
    expect(errorText(t, { code: 'project_not_found' })).toBe("That project doesn't exist any more. Pick another.");
    expect(errorText(t, { code: 'something_else' })).toBe("That didn't work. Try again.");
  });
});

describe('FeedbackSettingsPage', () => {
  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
  });
  beforeEach(async () => {
    await i18n.changeLanguage('en');
  });

  it('sends a non-Owner to the profile without asking for the sites', async () => {
    const { reads } = fakeApi(workspace('member'), [feedbackKey()]);
    show();
    expect(await screen.findByTestId('redirect')).toHaveTextContent('/w/$workspace/settings/profile');
    expect(reads).not.toContain('/feedback/keys');
  });

  it('shows each site as a card: live, not seen yet, or stopped and closed', async () => {
    fakeApi(workspace('owner'), [
      live(),
      feedbackKey({ id: 'k2', name: 'kupro.dk', origins: ['https://kupro.dk'] }),
      feedbackKey({ id: 'k3', name: 'old.dk', revokedAt: '2026-12-01T10:00:00Z' }),
    ]);
    show();
    const cards = await screen.findAllByTestId('feedback-site');
    expect(within(cards[0]!).getByTestId('feedback-status')).toHaveTextContent(/^Live · last seen/);
    expect(within(cards[1]!).getByTestId('feedback-status')).toHaveTextContent('Not seen on kupro.dk yet');
    expect(within(cards[2]!).getByTestId('feedback-status')).toHaveTextContent(/^Stopped/);
    expect(cards[2]!.tagName).not.toBe('BUTTON');
    expect(within(cards[0]!).getByRole('img', { name: 'skoleoverblikket.dk with the feedback button' })).toHaveTextContent('Feedback');
  });

  it("keeps the site's address out of a masked screenshot, on the cards and every tab", async () => {
    for (const site of [feedbackKey(), live()]) {
      fakeApi(workspace('owner'), [site]);
      show();
      await screen.findByTestId('feedback-site');
      expect(unmaskedText()).not.toContain('skoleoverblikket');
      await openSite('skoleoverblikket.dk');
      for (const tab of ['Install', 'Button', 'Access']) {
        fireEvent.click(screen.getByRole('tab', { name: tab }));
        expect(unmaskedText()).not.toContain('skoleoverblikket');
      }
      cleanup();
    }
  });

  it('adds a site from its address and project, then opens it on Install with the one line', async () => {
    const { writes } = fakeApi(workspace('owner'), []);
    show();
    fireEvent.click(await screen.findByTestId('feedback-add'));
    await screen.findByRole('option', { name: 'WEB · Website' });
    fireEvent.change(screen.getByLabelText('Address'), { target: { value: ' https://kupro.dk/ ' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));

    await waitFor(() =>
      expect(writes[0]).toEqual({ method: 'POST', path: '/feedback/keys', body: { name: 'kupro.dk', project: 'WEB', origins: ['https://kupro.dk'] } }),
    );
    expect(await screen.findByRole('tab', { name: 'Install', selected: true })).toBeInTheDocument();
    expect(screen.getByTestId('feedback-snippet')).toHaveTextContent('/feedback/embed.js" data-key="kfb_pub_NEWNEWNEWNEWNEWNEWNEWe41c"');
    expect(screen.getByTestId('feedback-waiting')).toHaveTextContent('Waiting for kupro.dk…');
  });

  it('makes a new project for the reports, then the site that reports to it', async () => {
    const { writes } = fakeApi(workspace('owner'), []);
    show();
    fireEvent.click(await screen.findByTestId('feedback-add'));
    await screen.findByRole('option', { name: 'WEB · Website' });
    fireEvent.change(screen.getByLabelText('Address'), { target: { value: 'kupro.dk' } });
    fireEvent.change(screen.getByLabelText('Reports go to'), { target: { value: '+new' } });
    fireEvent.change(screen.getByLabelText('Project name'), { target: { value: 'Kupro Site' } });
    expect(screen.getByText('Issues will be KUPR-1, KUPR-2, …')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));

    await waitFor(() => expect(writes).toHaveLength(2));
    expect(writes[0]).toEqual({ method: 'POST', path: '/projects', body: { key: 'KUPR', name: 'Kupro Site' } });
    expect(writes[1]?.body).toEqual({ name: 'kupro.dk', project: 'KUPR', origins: ['kupro.dk'] });
    expect(await screen.findByRole('tab', { name: 'Install', selected: true })).toBeInTheDocument();
  });

  it('keeps http:// for a local site and cuts a long name, not its address', async () => {
    const { writes } = fakeApi(workspace('owner'), []);
    const add = async (address: string) => {
      show();
      fireEvent.click(await screen.findByTestId('feedback-add'));
      await screen.findByRole('option', { name: 'WEB · Website' });
      fireEvent.change(screen.getByLabelText('Address'), { target: { value: address } });
      fireEvent.click(screen.getByRole('button', { name: 'Add' }));
      await screen.findByRole('tab', { name: 'Install' });
      cleanup();
    };
    await add('http://localhost:5173');
    expect(writes[0]?.body).toEqual({ name: 'localhost:5173', project: 'WEB', origins: ['http://localhost:5173'] });
    const long = `${'a'.repeat(50)}.${'b'.repeat(50)}.com`;
    await add(long);
    expect(writes[1]?.body).toEqual({ name: long.slice(0, 100), project: 'WEB', origins: [long] });
  });

  it('says why the API refused an address', async () => {
    fakeApi(workspace('owner'), []);
    show();
    fireEvent.click(await screen.findByTestId('feedback-add'));
    await screen.findByRole('option', { name: 'WEB · Website' });
    fireEvent.change(screen.getByLabelText('Address'), { target: { value: 'ftp://kupro.dk' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    expect(await screen.findByRole('alert')).toHaveTextContent("That isn't a site address");
    expect(screen.queryByRole('tab')).toBeNull();
  });

  it("gives each platform its steps, npm its code, and a guide link for the site's developer", async () => {
    const writeText = vi.fn(() => Promise.resolve());
    Object.assign(navigator, { clipboard: { writeText } });
    fakeApi(workspace('owner'), [feedbackKey()]);
    show();
    await openSite('skoleoverblikket.dk');
    fireEvent.click(screen.getByRole('button', { name: 'Shopify' }));
    expect(screen.getByText('Online Store → Themes → ⋯ → Edit code → theme.liquid.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Tag Manager/ })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'React, Vue… (npm)' }));
    expect(screen.getByTestId('feedback-snippet')).toHaveTextContent("key: 'kfb_pub_abcdefghijklmnopqrst3fa1'");

    fireEvent.click(screen.getByTestId('feedback-handoff'));
    expect(writeText).toHaveBeenCalledWith(`${window.location.origin}/install/kfb_pub_abcdefghijklmnopqrst3fa1?site=skoleoverblikket.dk`);
  });

  it('turns green once the button has loaded on the site, and then opens on Button', async () => {
    fakeApi(workspace('owner'), [live()]);
    show();
    await openSite('skoleoverblikket.dk');
    expect(screen.getByRole('tab', { name: 'Button', selected: true })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('tab', { name: 'Install' }));
    expect(screen.getByTestId('feedback-live')).toHaveTextContent('The button is live on skoleoverblikket.dk.');
  });

  it("sends only what changed in the button, and Standard and an empty text go back to the widget's own", async () => {
    const { writes } = fakeApi(workspace('owner'), [
      live({ appearance: { trigger: 'floating', position: 'bottomRight', buttonText: 'Report', accent: '#123456' } }),
    ]);
    show();
    await openSite('skoleoverblikket.dk');
    const form = screen.getByRole('form', { name: 'Button' });
    expect(within(form).getByRole('button', { name: 'Save' })).toBeDisabled();
    fireEvent.click(within(form).getByRole('button', { name: 'Bottom left' }));
    fireEvent.change(within(form).getByLabelText('Text'), { target: { value: '' } });
    fireEvent.click(within(form).getByRole('button', { name: 'Standard' }));
    expect(within(form).getByRole('img')).toHaveTextContent('Feedback');
    fireEvent.click(within(form).getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]).toEqual({ method: 'PATCH', path: '/feedback/keys/k1', body: { position: 'bottomLeft', buttonText: '', accent: '' } });
  });

  it('switches the floating button off, which hides where it would sit', async () => {
    const { writes } = fakeApi(workspace('owner'), [live()]);
    show();
    await openSite('skoleoverblikket.dk');
    const form = screen.getByRole('form', { name: 'Button' });
    fireEvent.click(within(form).getByRole('switch', { name: 'Floating button' }));
    expect(within(form).queryByText('Corner')).toBeNull();
    expect(within(form).getByText(/feedback\.open\(\)/)).toBeInTheDocument();
    fireEvent.click(within(form).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes[0]?.body).toEqual({ trigger: 'none' }));
  });

  it('turns the status emails off and on', async () => {
    const { writes } = fakeApi(workspace('owner'), [feedbackKey({ statusEmails: false })]);
    show();
    await openSite('skoleoverblikket.dk', 'Access');
    const emails = screen.getByRole('switch', { name: 'Status emails' });
    expect(emails).toHaveAttribute('aria-checked', 'false');
    fireEvent.click(emails);
    await waitFor(() => expect(writes).toEqual([{ method: 'PATCH', path: '/feedback/keys/k1', body: { statusEmails: true } }]));
  });

  it('adds an allowed site, keeps the last one, and stops the button only after the Owner confirms', async () => {
    const { writes } = fakeApi(workspace('owner'), [feedbackKey()]);
    show();
    await openSite('skoleoverblikket.dk', 'Access');
    expect(screen.getByRole('button', { name: 'Remove skoleoverblikket.dk' })).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    fireEvent.change(screen.getByLabelText('Address'), { target: { value: 'www.skoleoverblikket.dk' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    await waitFor(() =>
      expect(writes[0]).toEqual({ method: 'PATCH', path: '/feedback/keys/k1', body: { origins: ['https://skoleoverblikket.dk', 'www.skoleoverblikket.dk'] } }),
    );

    const confirm = vi.spyOn(window, 'confirm').mockReturnValueOnce(false);
    fireEvent.click(screen.getByRole('button', { name: 'Stop the button' }));
    expect(confirm).toHaveBeenCalledOnce();
    expect(writes).toHaveLength(1);
    confirm.mockReturnValueOnce(true);
    fireEvent.click(screen.getByRole('button', { name: 'Stop the button' }));
    await waitFor(() => expect(writes[1]).toEqual({ method: 'DELETE', path: '/feedback/keys/k1', body: null }));
    // A stopped site closes and shows as stopped among the cards.
    expect(await screen.findByText(/^Stopped/)).toBeInTheDocument();
  });
});

describe('InstallGuidePage', () => {
  afterEach(cleanup);

  it('gives whoever edits the site the steps and the line, without signing in', async () => {
    await i18n.changeLanguage('en');
    show(<InstallGuidePage />);
    expect(screen.getByRole('heading', { name: 'Add the feedback button to kupro.dk' })).toBeInTheDocument();
    expect(screen.getByTestId('feedback-snippet')).toHaveTextContent(`data-key="${route.key}"`);
  });

  it.each(["kfb_pub_x'+alert(1)+'", 'kfb_pub_x" onload="alert(1)', 'kfb_pub_short'])('gives no code to copy for a key that is not one: %s', async (key) => {
    await i18n.changeLanguage('en');
    const good = route.key;
    route.key = key;
    show(<InstallGuidePage />);
    route.key = good;
    expect(screen.getByRole('alert')).toHaveTextContent("This link isn't complete");
    expect(screen.queryByTestId('feedback-snippet')).toBeNull();
  });
});
