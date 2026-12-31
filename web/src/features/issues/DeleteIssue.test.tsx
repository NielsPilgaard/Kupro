import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { client } from '../../api/client';
import { getIssueQueryKey, listIssuesQueryKey } from '../../api/gen/@tanstack/react-query.gen';
import type { IssueDeletionCheck, IssueDetail, IssueSummary } from '../../api/gen/types.gen';
import { useRealtime } from '../../api/realtime';
import { UiProvider } from '../../app/UiContext';
import { ToastProvider } from '../../components/Toasts';
import i18n from '../../i18n';
import { IssuePanel } from './IssuePanel';

const { navigate, handlers } = vi.hoisted(() => ({ navigate: vi.fn(), handlers: new Map<string, (event: unknown) => void>() }));

vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  useNavigate: () => navigate,
  Link: ({ children }: { children: React.ReactNode }) => <a href="/">{children}</a>,
}));

vi.mock('@microsoft/signalr', () => {
  const connection = { on: (name: string, handler: (event: unknown) => void) => handlers.set(name, handler), onreconnected: () => {}, start: async () => {}, stop: async () => {}, invoke: async () => true };
  const builder = { withUrl: () => builder, withAutomaticReconnect: () => builder, configureLogging: () => builder, build: () => connection };
  return { HubConnectionBuilder: function () { return builder; }, LogLevel: { Warning: 3 } };
});

window.matchMedia = () => ({ matches: false, addEventListener: () => {}, removeEventListener: () => {} }) as unknown as MediaQueryList;

const row = (key: string): IssueSummary => ({
  id: key, key, type: 'task', title: `Title of ${key}`, state: 'todo', priority: 'none', assignee: null, parentKey: null, effort: null, startDate: null,
  dueDate: null, labels: [], rank: 1, sprintId: null, createdAt: '2026-11-01T10:00:00Z', updatedAt: '2026-11-01T10:00:00Z', version: 1,
});
const detail: IssueDetail = {
  ...row('KUP-12'), projectKey: 'KUP', description: null, parent: null, childEffort: null, children: [], relations: [],
  createdBy: { id: 'u1', name: 'Ada', kind: 'human' }, completedAt: null,
};
const listKey = listIssuesQueryKey({ path: { workspace: 'acme' }, query: { limit: 200 } });

describe('Deleting an issue', () => {
  let check: IssueDeletionCheck;
  let role: string;
  let deleted: string[];
  let patched: string[];
  let refusal: { status: number; code: string } | null;
  let issueAnswer: () => Response;

  beforeEach(async () => {
    await i18n.changeLanguage('en');
    navigate.mockClear();
    handlers.clear();
    check = { key: 'KUP-12', subIssues: 3, comments: 2, files: 1, decisions: 1, reviews: 1, blockerCount: 0, blockers: [], version: 'v1' };
    role = 'member';
    deleted = [];
    patched = [];
    refusal = null;
    issueAnswer = () => Response.json(detail);
    client.setConfig({
      baseUrl: 'http://test',
      fetch: async (input: RequestInfo | URL) => {
        const request = input as Request;
        const url = new URL(request.url);
        if (request.method === 'DELETE') {
          deleted.push(url.pathname.split('/issues/')[1] + url.search);
          return refusal ? Response.json({ status: refusal.status, code: refusal.code }, { status: refusal.status }) : new Response(null, { status: 204 });
        }
        if (request.method === 'PATCH') {
          patched.push(await request.clone().text());
          return Response.json({ ...detail, state: 'canceled' });
        }
        if (url.pathname.endsWith('/deletion')) return Response.json(check);
        if (/\/issues\/(kup-12|old-5)$/i.test(url.pathname)) return issueAnswer();
        if (url.pathname.endsWith('/workspaces/acme')) return Response.json({ role, timeRegistration: false });
        if (url.pathname.endsWith('/members')) return Response.json([{ id: 'anna', name: 'Anna', kind: 'human', email: 'anna@example.com' }, { id: 'me', name: 'Me', kind: 'human', email: 'me@example.com' }]);
        if (url.pathname.endsWith('/me')) return Response.json({ email: 'me@example.com' });
        if (url.pathname.endsWith('/issues')) return Response.json({ items: [row('KUP-13')], nextCursor: null });
        return Response.json([]);
      },
    });
  });

  afterEach(cleanup);

  function Live({ issueKey }: { issueKey: string }) {
    useRealtime('acme', issueKey);
    return null;
  }

  function open(issueKey = 'KUP-12') {
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000 } } });
    qc.setQueryData(listKey, { items: [row('KUP-12'), row('KUP-13')], nextCursor: null });
    render(
      <QueryClientProvider client={qc}>
        <ToastProvider>
          <UiProvider>
            <Live issueKey={issueKey} />
            <IssuePanel workspace="acme" issueKey={issueKey} />
          </UiProvider>
        </ToastProvider>
      </QueryClientProvider>,
    );
    return qc;
  }

  async function ask() {
    fireEvent.click(await screen.findByRole('button', { name: 'More' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'Delete issue…' }));
    return screen.findByRole('dialog');
  }

  const closed = (search: Record<string, unknown>) => (navigate.mock.lastCall![0] as { search(prev: object): object }).search(search);

  it('counts what goes, focuses Cancel, and deletes only on the button', async () => {
    const qc = open();
    const dialog = await ask();

    expect(await screen.findByRole('heading', { name: "Delete KUP-12 and its 3 sub-issues? This can't be undone." })).toBeInTheDocument();
    expect(dialog).toHaveTextContent('Also deleted: 2 comments, 1 file, 1 decision, 1 review.');
    expect(screen.getByRole('button', { name: 'Cancel' })).toHaveFocus();
    expect(deleted).toEqual([]);

    fireEvent.click(screen.getByRole('button', { name: 'Delete 4 issues' }));

    expect(await screen.findByText('KUP-12 deleted')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Undo' })).not.toBeInTheDocument();
    expect(deleted).toEqual(['KUP-12?withSubIssues=true&version=v1']);
    expect(closed({ view: 'list', issue: 'KUP-12' })).toEqual({ view: 'list', issue: undefined });
    expect(closed({ issue: 'KUP-13' })).toEqual({ issue: 'KUP-13' });
    expect(qc.getQueryData<{ items: IssueSummary[] }>(listKey)!.items.map((i) => i.key)).toEqual(['KUP-13']);
  });

  it.each(['kup-12', 'OLD-5'])('closes a panel that was opened with %s', async (key) => {
    open(key);
    await ask();
    fireEvent.click(await screen.findByRole('button', { name: 'Delete 4 issues' }));

    expect(await screen.findByText('KUP-12 deleted')).toBeInTheDocument();
    expect(deleted).toEqual(['KUP-12?withSubIssues=true&version=v1']);
    expect(closed({ issue: key })).toEqual({ issue: undefined });
  });

  it('says why it is blocked, lists the issues, and offers Canceled instead of Delete', async () => {
    check = { ...check, blockerCount: 60, blockers: [{ kind: 'time', issueKey: 'KUP-14' }, { kind: 'closedSprint', issueKey: 'KUP-12' }, { kind: 'notCreator', issueKey: 'KUP-15' }] };
    open();
    await ask();

    expect(await screen.findByRole('heading', { name: "KUP-12 can't be deleted" })).toBeInTheDocument();
    expect(screen.getByRole('list', { name: 'Time is or was logged on:' })).toHaveTextContent('KUP-14');
    expect(screen.getByRole('list', { name: "Part of a closed sprint's report:" })).toHaveTextContent('KUP-12');
    expect(screen.getByRole('list', { name: /only an Owner can delete/ })).toHaveTextContent('KUP-15');
    expect(screen.getByText('And 57 more.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Delete/ })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Mark as Canceled' }));

    await waitFor(() => expect(patched).toEqual(['{"state":"canceled"}']));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(deleted).toEqual([]);
  });

  it('checks again when the issue changed under it, and stays open', async () => {
    refusal = { status: 409, code: 'issue_has_time' };
    open();
    await ask();
    const button = await screen.findByRole('button', { name: 'Delete 4 issues' });
    check = { ...check, blockerCount: 1, blockers: [{ kind: 'time', issueKey: 'KUP-12' }] };
    fireEvent.click(button);

    expect(await screen.findByRole('heading', { name: "KUP-12 can't be deleted" })).toBeInTheDocument();
    expect(navigate).not.toHaveBeenCalled();
  });

  it('is not offered to guests', async () => {
    role = 'guest';
    const qc = open();
    await waitFor(() => expect(qc.isFetching()).toBe(0));

    expect(screen.queryByRole('button', { name: 'More' })).not.toBeInTheDocument();
  });

  it('closes on Escape without closing the panel, and gives focus back', async () => {
    open();
    await ask();
    fireEvent.keyDown(screen.getByRole('button', { name: 'Cancel' }), { key: 'Escape' });

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'More' })).toHaveFocus();
    expect(navigate).not.toHaveBeenCalled();
  });

  it("tells who deleted the open issue, closes the panel and drops it from the lists", async () => {
    const qc = open();
    await waitFor(() => expect(qc.isFetching()).toBe(0));

    handlers.get('issuesDeleted')!({ keys: ['KUP-12'], actorId: 'anna', via: 'web' });

    expect(await screen.findByText('KUP-12 was deleted by Anna')).toBeInTheDocument();
    expect(closed({ issue: 'KUP-12' })).toEqual({ issue: undefined });
    expect(qc.getQueryData<{ items: IssueSummary[] }>(listKey)!.items.map((i) => i.key)).toEqual(['KUP-13']);
    // Not fetched again while it closes: that would be a 404.
    expect(qc.getQueryState(getIssueQueryKey({ path: { workspace: 'acme', key: 'KUP-12' } }))!.fetchStatus).toBe('idle');
  });

  it('closes a panel open on the old key of an issue someone deleted', async () => {
    const qc = open('OLD-5');
    await waitFor(() => expect(qc.isFetching()).toBe(0));

    handlers.get('issuesDeleted')!({ keys: ['KUP-12'], actorId: 'anna', via: 'web' });

    expect(await screen.findByText('KUP-12 was deleted by Anna')).toBeInTheDocument();
    expect(closed({ issue: 'OLD-5' })).toEqual({ issue: undefined });
  });

  it('closes without a word when I deleted it in another tab', async () => {
    const qc = open();
    await waitFor(() => expect(qc.isFetching()).toBe(0));

    handlers.get('issuesDeleted')!({ keys: ['KUP-12'], actorId: 'me', via: 'web' });

    expect(closed({ issue: 'KUP-12' })).toEqual({ issue: undefined });
    expect(screen.queryByText(/was deleted by/)).not.toBeInTheDocument();
  });

  it('says who deleted a key that is opened later, and shows no fields', async () => {
    issueAnswer = () =>
      Response.json({ code: 'issue_not_found', deletion: { key: 'KUP-12', by: { id: 'anna', name: 'Anna', kind: 'human' }, via: 'web', at: '2026-11-03T10:00:00Z' } }, { status: 404 });
    open();

    expect(await screen.findByText(/^KUP-12 was deleted by Anna on /)).toBeInTheDocument();
    expect(screen.queryByLabelText('Title')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'More' })).not.toBeInTheDocument();
  });
});
