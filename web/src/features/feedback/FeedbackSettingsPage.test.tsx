import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { client } from '../../api/client';
import type { FeedbackKeyResponse, WorkspaceResponse } from '../../api/gen/types.gen';
import { UiProvider } from '../../app/UiContext';
import { ToastProvider } from '../../components/Toasts';
import i18n from '../../i18n';
import { FeedbackSettingsPage } from './FeedbackSettingsPage';
import { errorText, keyHint, snippet, splitSites } from './feedbackKeys';

vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  useParams: () => ({ workspace: 'acme' }),
  Link: ({ children }: { children: React.ReactNode }) => <a href="/">{children}</a>,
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
  name: 'Skoleoverblikket',
  key: 'kfb_pub_abcdefghijklmnopqrst3fa1',
  project: 'SKOLE',
  origins: ['https://skoleoverblikket.dk'],
  appearance: {
    trigger: 'floating',
    position: 'bottomRight',
    buttonText: null,
    accent: null,
  },
  createdAt: '2026-12-18T10:00:00Z',
  lastUsedAt: null,
  revokedAt: null,
  ...over,
});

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
        const sent = body as {
          name: string;
          project: string;
          origins: string[];
        };
        if (sent.origins.some((o) => o.startsWith('ftp:'))) return Response.json({ code: 'origin_invalid' }, { status: 400 });
        const made = feedbackKey({
          id: 'k9',
          name: sent.name,
          project: sent.project,
          origins: sent.origins.map((o) => `https://${o}`),
          key: 'kfb_pub_NEWNEWNEWNEWNEWNEWNEWe41c',
        });
        keys.unshift(made);
        return Response.json(made, { status: 201 });
      }
      if (request.method === 'DELETE') {
        const k = keys.find((x) => path.endsWith(x.id))!;
        k.revokedAt = '2026-12-19T09:00:00Z';
        return new Response(null, { status: 204 });
      }
      if (request.method === 'PATCH') return Response.json(keys[0]);
      return Response.json({}, { status: 404 });
    },
  });
  return { writes, reads };
}

function open() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <ToastProvider>
        <UiProvider>
          <FeedbackSettingsPage />
        </UiProvider>
      </ToastProvider>
    </QueryClientProvider>,
  );
}

window.matchMedia = () =>
  ({
    matches: false,
    addEventListener: () => {},
    removeEventListener: () => {},
  }) as unknown as MediaQueryList;

describe('feedbackKeys', () => {
  it('splits sites on commas, spaces and new lines', () => {
    expect(splitSites(' a.dk, b.dk\nhttp://localhost:5173  ,, ')).toEqual(['a.dk', 'b.dk', 'http://localhost:5173']);
  });

  it('shortens a key to its prefix and last four', () => {
    expect(keyHint('kfb_pub_abcdefghijklmnopqrst3fa1')).toBe('kfb_pub_…3fa1');
  });

  it('puts the endpoint, key and locale in both snippets', () => {
    for (const kind of ['npm', 'module'] as const) {
      const code = snippet(kind, {
        endpoint: 'https://app.kupro.dk/api/v1/feedback',
        key: 'kfb_pub_x',
        locale: 'da',
      });
      expect(code).toContain("endpoint: 'https://app.kupro.dk/api/v1/feedback'");
      expect(code).toContain("key: 'kfb_pub_x'");
      expect(code).toContain("locale: 'da'");
    }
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

  it('sends a non-Owner to the profile without asking for the keys', async () => {
    const { reads } = fakeApi(workspace('member'), [feedbackKey()]);
    open();
    expect(await screen.findByTestId('redirect')).toHaveTextContent('/w/$workspace/settings/profile');
    expect(reads).not.toContain('/feedback/keys');
  });

  it('lists keys with their hint and sites, and revoked ones without actions', async () => {
    fakeApi(workspace('owner'), [
      feedbackKey(),
      feedbackKey({
        id: 'k2',
        name: 'Old site',
        revokedAt: '2026-12-01T10:00:00Z',
      }),
    ]);
    open();
    const rows = await screen.findAllByTestId('feedback-key');
    expect(within(rows[0]!).getByText('kfb_pub_…3fa1')).toBeInTheDocument();
    expect(within(rows[0]!).getByText('skoleoverblikket.dk')).toBeInTheDocument();
    expect(within(rows[0]!).getByRole('button', { name: 'Revoke' })).toBeInTheDocument();
    expect(within(rows[1]!).queryByRole('button')).toBeNull();
    expect(within(rows[1]!).getByText(/^Revoked/)).toBeInTheDocument();
    // The snippet offers only the active key.
    expect(screen.getByTestId('feedback-snippet')).toHaveTextContent('kfb_pub_abcdefghijklmnopqrst3fa1');
    expect(screen.queryByLabelText('Key')).toBeNull();
  });

  it('creates a key for a project and its sites, then shows it and puts it in the snippet', async () => {
    const { writes } = fakeApi(workspace('owner'), []);
    open();
    fireEvent.change(await screen.findByLabelText('Name'), {
      target: { value: ' Website ' },
    });
    await screen.findByRole('option', { name: 'WEB · Website' });
    fireEvent.change(screen.getByLabelText(/^Allowed sites/), {
      target: { value: 'kupro.dk, www.kupro.dk' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Create key' }));

    const made = await screen.findByTestId('feedback-key-created');
    expect(made).toHaveTextContent('New key for Website.');
    expect(made).toHaveTextContent('kfb_pub_NEWNEWNEWNEWNEWNEWNEWe41c');
    expect(writes[0]).toEqual({
      method: 'POST',
      path: '/feedback/keys',
      body: {
        name: 'Website',
        project: 'WEB',
        origins: ['kupro.dk', 'www.kupro.dk'],
      },
    });
    await waitFor(() => expect(screen.getByTestId('feedback-snippet')).toHaveTextContent('kfb_pub_NEWNEWNEWNEWNEWNEWNEWe41c'));
  });

  it('says why the API refused a site', async () => {
    fakeApi(workspace('owner'), []);
    open();
    fireEvent.change(await screen.findByLabelText('Name'), {
      target: { value: 'Website' },
    });
    await screen.findByRole('option', { name: 'WEB · Website' });
    fireEvent.change(screen.getByLabelText(/^Allowed sites/), {
      target: { value: 'ftp://kupro.dk' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Create key' }));
    expect(await screen.findByRole('alert')).toHaveTextContent("One of the sites isn't a site");
    expect(screen.queryByTestId('feedback-key-created')).toBeNull();
  });

  it('revokes only after the Owner confirms', async () => {
    const { writes } = fakeApi(workspace('owner'), [feedbackKey()]);
    open();
    const row = (await screen.findAllByTestId('feedback-key'))[0]!;
    const confirm = vi.spyOn(window, 'confirm').mockReturnValueOnce(false);
    fireEvent.click(within(row).getByRole('button', { name: 'Revoke' }));
    expect(confirm).toHaveBeenCalledOnce();
    expect(writes).toHaveLength(0);

    confirm.mockReturnValueOnce(true);
    fireEvent.click(within(row).getByRole('button', { name: 'Revoke' }));
    await waitFor(() => expect(writes).toEqual([{ method: 'DELETE', path: '/feedback/keys/k1', body: null }]));
    expect(await screen.findByText(/^Revoked/)).toBeInTheDocument();
  });

  it("sends only what changed in a key's button, and an empty text and colour go back to the widget's own", async () => {
    const { writes } = fakeApi(workspace('owner'), [
      feedbackKey({
        appearance: {
          trigger: 'floating',
          position: 'bottomRight',
          buttonText: 'Report',
          accent: '#123456',
        },
      }),
    ]);
    open();
    fireEvent.click(await screen.findByRole('button', { name: 'Edit' }));
    const form = screen.getByRole('form', { name: 'Edit Skoleoverblikket' });
    fireEvent.click(within(form).getByRole('button', { name: 'Bottom left' }));
    fireEvent.change(within(form).getByLabelText('Button text'), {
      target: { value: '' },
    });
    fireEvent.click(within(form).getByRole('switch', { name: 'Own colour' }));
    fireEvent.click(within(form).getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]).toEqual({
      method: 'PATCH',
      path: '/feedback/keys/k1',
      body: { position: 'bottomLeft', buttonText: '', accent: '' },
    });
  });

  it('switches the floating button off, which hides where it would sit', async () => {
    const { writes } = fakeApi(workspace('owner'), [feedbackKey()]);
    open();
    fireEvent.click(await screen.findByRole('button', { name: 'Edit' }));
    const form = screen.getByRole('form', { name: 'Edit Skoleoverblikket' });
    fireEvent.click(within(form).getByRole('switch', { name: 'Floating button' }));
    expect(within(form).queryByText('Corner')).toBeNull();
    expect(within(form).getByText(/feedback\.open\(\)/)).toBeInTheDocument();
    fireEvent.click(within(form).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(writes[0]?.body).toEqual({ trigger: 'none' }));
  });

  it('saves nothing when nothing changed', async () => {
    const { writes } = fakeApi(workspace('owner'), [feedbackKey()]);
    open();
    fireEvent.click(await screen.findByRole('button', { name: 'Edit' }));
    fireEvent.click(within(screen.getByRole('form', { name: 'Edit Skoleoverblikket' })).getByRole('button', { name: 'Save' }));
    expect(screen.queryByRole('form', { name: 'Edit Skoleoverblikket' })).toBeNull();
    expect(writes).toHaveLength(0);
  });
});
