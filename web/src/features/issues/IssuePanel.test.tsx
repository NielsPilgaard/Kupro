import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { client } from '../../api/client';
import { getIssueQueryKey, listIssuesQueryKey } from '../../api/gen/@tanstack/react-query.gen';
import type { IssueDetail, IssueSummary } from '../../api/gen/types.gen';
import { UiProvider } from '../../app/UiContext';
import { ToastProvider } from '../../components/Toasts';
import i18n from '../../i18n';
import { IssuePanel } from './IssuePanel';

const navigate = vi.hoisted(() => vi.fn());

vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  useNavigate: () => navigate,
  Link: ({ children }: { children: React.ReactNode }) => <a href="/">{children}</a>,
}));

const row: IssueSummary = {
  id: '00000000-0000-0000-0000-000000000001',
  key: 'CORE-1',
  type: 'task',
  title: 'Render curves',
  state: 'inProgress',
  priority: 'high',
  assignee: { id: 'u1', name: 'Ada Lovelace', kind: 'human' },
  parentKey: null,
  effort: 3,
  startDate: null,
  dueDate: null,
  labels: ['ui'],
  rank: 1,
  sprintId: null,
  createdAt: '2026-11-01T10:00:00Z',
  updatedAt: '2026-11-01T10:00:00Z',
  version: 1,
};

const detail: IssueDetail = {
  ...row,
  projectKey: 'CORE',
  description: 'The real description',
  parent: null,
  childEffort: null,
  children: [],
  relations: [],
  createdBy: { id: 'u1', name: 'Ada Lovelace', kind: 'human' },
  completedAt: null,
};

window.matchMedia = () => ({ matches: false, addEventListener: () => {}, removeEventListener: () => {} }) as unknown as MediaQueryList;

describe('IssuePanel', () => {
  let release: (issue: IssueDetail | null) => void;
  let writes: string[];
  let failWrites: boolean;

  afterEach(cleanup);

  beforeEach(async () => {
    await i18n.changeLanguage('en');
    navigate.mockClear();
    writes = [];
    failWrites = false;
    const detailResponse = new Promise<IssueDetail | null>((resolve) => (release = resolve));

    client.setConfig({
      baseUrl: 'http://test',
      fetch: async (input: RequestInfo | URL) => {
        const request = input as Request;
        if (request.method !== 'GET') {
          writes.push(await request.clone().text());
          return failWrites ? Response.json({ code: 'boom' }, { status: 500 }) : Response.json(detail);
        }

        if (!/\/issues\/(CORE|OLD)-1$/.test(new URL(request.url).pathname)) return Response.json([]);
        const issue = await detailResponse;
        return issue ? Response.json(issue) : Response.json({ code: 'issue_not_found' }, { status: 404 });
      },
    });
  });

  function open(cached: IssueSummary[] = [row], workspace = 'acme', issueKey = 'CORE-1') {
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    if (cached.length) qc.setQueryData(listIssuesQueryKey({ path: { workspace }, query: { limit: 200 } }), { items: cached, nextCursor: null });
    render(
      <QueryClientProvider client={qc}>
        <ToastProvider>
          <UiProvider>
            <IssuePanel workspace="acme" issueKey={issueKey} />
          </UiProvider>
        </ToastProvider>
      </QueryClientProvider>,
    );
    return qc;
  }

  const title = () => screen.queryByLabelText<HTMLTextAreaElement>('Title');
  const descriptionTab = () => screen.getByRole('tabpanel');

  it('shows the list row at once while the detail is delayed', async () => {
    open();

    expect(title()).toHaveValue('Render curves');
    expect(screen.getByRole('button', { name: /^State:/ })).toHaveTextContent('In Progress');
    expect(screen.getByRole('button', { name: /^Priority:/ })).toHaveTextContent('High');
    expect(screen.getByRole('button', { name: /^Assignee:/ })).toHaveTextContent('Ada Lovelace');
    expect(screen.getByRole('button', { name: /^Labels:/ })).toHaveTextContent('ui');
    expect(screen.getByLabelText(i18n.t('issue.effort'))).toHaveValue('3');

    release(detail);
    expect(await screen.findByText('The real description')).toBeInTheDocument();
  });

  // Task 086: realtime changes are announced under the issue's own key.
  it('moves a panel opened with an old key to the key the issue has now', async () => {
    const qc = open([], 'acme', 'OLD-1');
    release(detail);
    await screen.findByText('The real description');

    const { replace, search } = navigate.mock.lastCall![0] as { replace: boolean; search(prev: object): object };
    expect(replace).toBe(true);
    expect(search({ view: 'list', issue: 'OLD-1' })).toEqual({ view: 'list', issue: 'CORE-1' });
    expect(qc.getQueryData(getIssueQueryKey({ path: { workspace: 'acme', key: 'CORE-1' } }))).toEqual(detail);
  });

  it('leaves a panel opened with the key the issue has', async () => {
    open();
    release(detail);
    await screen.findByText('The real description');
    expect(navigate).not.toHaveBeenCalled();
  });

  // Task 068: an outside press must not close the panel over a title whose save hasn't landed.
  it('keeps a changed title marked unsaved until its save lands', async () => {
    open();
    release(detail);
    await screen.findByText('The real description');
    failWrites = true;

    fireEvent.change(title()!, { target: { value: 'Render splines' } });
    expect(title()).toHaveAttribute('data-unsaved');
    fireEvent.blur(title()!);
    await waitFor(() => expect(writes).toHaveLength(1));
    await new Promise((r) => setTimeout(r, 50));
    expect(title()).toHaveValue('Render splines');
    expect(title()).toHaveAttribute('data-unsaved');
  });

  it('never shows an empty placeholder as real data', async () => {
    open();

    expect(descriptionTab()).toHaveTextContent('Loading…');
    expect(screen.queryByText(i18n.t('issue.descriptionPlaceholder'))).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('tab', { name: 'Subtasks' }));
    expect(descriptionTab()).toHaveTextContent('Loading…');
    expect(screen.queryByText(i18n.t('issue.noSubtasks'))).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('tab', { name: 'Relations' }));
    expect(descriptionTab()).toHaveTextContent('Loading…');
    expect(screen.queryByRole('combobox', { name: i18n.t('issue.relationTarget') })).not.toBeInTheDocument();

    release(detail);
    expect(await screen.findByRole('combobox', { name: i18n.t('issue.relationTarget') })).toBeInTheDocument();
  });

  it('cannot save over a description it has not loaded', async () => {
    open();

    fireEvent.keyDown(document.body, { key: 'e' });
    expect(screen.queryByRole('textbox', { name: 'Description' })).not.toBeInTheDocument();

    release(detail);
    const editor = await screen.findByRole('textbox', { name: 'Description' });
    expect(editor).toHaveValue('The real description');

    fireEvent.blur(editor);
    expect(writes).toEqual([]);
  });

  describe('when someone else changes the description', () => {
    const theirs = { ...detail, description: 'Their description', version: 2 };
    const change = { version: 2, from: 1, diff: '--- CORE-1 version 1\n+++ CORE-1 version 2\n@@ -1,1 +1,1 @@\n-The real description\n+Their description\n' };
    let sent: { description?: string; ifVersion?: number }[];
    /** The issue as the server has it; a write from another version is refused. */
    let server: IssueDetail;

    beforeEach(() => {
      sent = [];
      server = detail;
      client.setConfig({
        fetch: async (input: RequestInfo | URL) => {
          const request = input as Request;
          if (request.method === 'PATCH') {
            const body = (await request.clone().json()) as { description: string; ifVersion: number };
            sent.push(body);
            if (body.ifVersion !== server.version) return Response.json({ code: 'description_changed', descriptionChange: change }, { status: 409 });
            server = { ...server, description: body.description, version: server.version + 1 };
            return Response.json(server);
          }
          return new URL(request.url).pathname.endsWith('/issues/CORE-1') ? Response.json(server) : Response.json([]);
        },
      });
    });

    const write = async (text: string) => {
      open();
      await screen.findByText('The real description');
      fireEvent.keyDown(document.body, { key: 'e' });
      const editor = await screen.findByRole('textbox', { name: 'Description' });
      fireEvent.change(editor, { target: { value: text } });
      return editor;
    };

    it('keeps the draft, shows what changed, and saves over it only when asked', async () => {
      const editor = await write('My description');
      server = theirs;
      fireEvent.blur(editor);

      const notice = await screen.findByText(i18n.t('issue.conflict.title'));
      expect(notice.closest('[role=alert]')).toHaveTextContent('+Their description');
      const kept = screen.getByRole('textbox', { name: 'Description' });
      expect(kept).toHaveValue('My description');
      expect(kept.closest('section')).toHaveAttribute('data-unsaved');
      fireEvent.blur(kept);
      expect(sent).toEqual([{ description: 'My description', ifVersion: 1 }]);

      fireEvent.click(screen.getByRole('button', { name: i18n.t('issue.conflict.keepMine') }));
      await waitFor(() => expect(screen.queryByText(i18n.t('issue.conflict.title'))).not.toBeInTheDocument());
      expect(sent[1]).toEqual({ description: 'My description', ifVersion: 2 });
      expect(server.description).toBe('My description');
    });

    it('keeps a draft that is refused after the panel closed', async () => {
      const editor = await write('My description');
      server = theirs;
      fireEvent.blur(editor);
      cleanup();
      await waitFor(() => expect(sent).toHaveLength(1));
      await new Promise((r) => setTimeout(r, 20));

      open();
      expect(await screen.findByText(i18n.t('issue.conflict.title'))).toBeInTheDocument();
      expect(screen.getByRole('textbox', { name: 'Description' })).toHaveValue('My description');
      fireEvent.click(screen.getByRole('button', { name: i18n.t('issue.conflict.dropMine') }));
      expect(await screen.findByText('Their description')).toBeInTheDocument();

      cleanup();
      open();
      expect(await screen.findByText('Their description')).toBeInTheDocument();
      expect(screen.queryByText(i18n.t('issue.conflict.title'))).not.toBeInTheDocument();
    });

    it('shows a refusal that arrives after the panel was opened again', async () => {
      const editor = await write('My description');
      server = theirs;
      let answer = () => {};
      const { fetch: real } = client.getConfig();
      client.setConfig({
        fetch: async (input: RequestInfo | URL) => {
          if ((input as Request).method === 'PATCH') await new Promise<void>((resolve) => (answer = resolve));
          return real!(input);
        },
      });
      fireEvent.blur(editor);
      cleanup();
      open();
      expect(await screen.findByText('Their description')).toBeInTheDocument();
      answer();

      expect(await screen.findByText(i18n.t('issue.conflict.title'))).toBeInTheDocument();
      expect(screen.getByRole('textbox', { name: 'Description' })).toHaveValue('My description');
      fireEvent.click(screen.getByRole('button', { name: i18n.t('issue.conflict.dropMine') }));
      expect(await screen.findByText('Their description')).toBeInTheDocument();
    });

    it('keeps an emptied description that was refused when opened from a row without its text', async () => {
      const editor = await write('');
      server = theirs;
      fireEvent.blur(editor);
      await screen.findByText(i18n.t('issue.conflict.title'));
      cleanup();

      open();
      await screen.findByText(i18n.t('issue.conflict.title'));
      expect(screen.getByRole('textbox', { name: 'Description' })).toHaveValue('');
      fireEvent.click(screen.getByRole('button', { name: i18n.t('issue.conflict.dropMine') }));
      expect(await screen.findByText('Their description')).toBeInTheDocument();
    });

    it('says so in a toast only while the notice is out of sight', async () => {
      const toast = i18n.t('errors.descriptionChanged', { key: 'CORE-1' });
      const editor = await write('My description');
      server = theirs;
      fireEvent.blur(editor);
      fireEvent.click(screen.getByRole('tab', { name: 'Activity' }));
      expect(await screen.findByText(toast)).toBeInTheDocument();

      fireEvent.click(screen.getByRole('tab', { name: 'Details' }));
      fireEvent.click(await screen.findByRole('button', { name: i18n.t('issue.conflict.dropMine') }));
      cleanup();

      server = detail;
      const again = await write('My description');
      server = theirs;
      fireEvent.blur(again);
      expect(await screen.findByText(i18n.t('issue.conflict.title'))).toBeInTheDocument();
      expect(screen.queryByText(toast)).not.toBeInTheDocument();
      fireEvent.click(screen.getByRole('button', { name: i18n.t('issue.conflict.dropMine') }));
    });

    it('goes back to the saved text when the draft is discarded', async () => {
      const editor = await write('My description');
      server = theirs;
      fireEvent.blur(editor);

      fireEvent.click(await screen.findByRole('button', { name: i18n.t('issue.conflict.dropMine') }));

      expect(await screen.findByText('Their description')).toBeInTheDocument();
      expect(screen.queryByRole('textbox', { name: 'Description' })).not.toBeInTheDocument();
      expect(sent).toHaveLength(1);
    });

    it('does not mistake its own save for someone else’s', async () => {
      const editor = await write('First');
      fireEvent.blur(editor);
      fireEvent.keyDown(document.body, { key: 'e' });
      const again = await screen.findByRole('textbox', { name: 'Description' });
      fireEvent.change(again, { target: { value: 'Second' } });
      fireEvent.blur(again);

      await waitFor(() => expect(sent.map((s) => s.ifVersion)).toEqual([1, 2]));
      await waitFor(() => expect(server.description).toBe('Second'));
      expect(screen.queryByText(i18n.t('issue.conflict.title'))).not.toBeInTheDocument();
    });
  });

  it('keeps every field read-only until the detail arrives', async () => {
    open();

    for (const name of [/^State:/, /^Priority:/, /^Assignee:/, /^Labels:/, /^Type:/, /^Sprint:/]) expect(screen.getByRole('button', { name })).toBeDisabled();
    expect(title()).toHaveAttribute('readonly');
    expect(screen.getByLabelText(i18n.t('issue.effort'))).toHaveAttribute('readonly');

    release(detail);
    await waitFor(() => expect(screen.getByRole('button', { name: /^State:/ })).toBeEnabled());
    expect(title()).not.toHaveAttribute('readonly');
    expect(screen.getByLabelText(i18n.t('issue.effort'))).not.toHaveAttribute('readonly');
  });

  it('replaces values from a stale row, so a blur cannot save them back', async () => {
    open([{ ...row, title: 'Old title', effort: 1 }]);
    expect(title()).toHaveValue('Old title');

    release(detail);
    await waitFor(() => expect(title()).toHaveValue('Render curves'));
    expect(screen.getByLabelText(i18n.t('issue.effort'))).toHaveValue('3');

    fireEvent.blur(title()!);
    fireEvent.blur(screen.getByLabelText(i18n.t('issue.effort')));
    expect(writes).toEqual([]);
  });

  it('takes the newest copy when lists disagree', () => {
    open([
      { ...row, title: 'Older' },
      { ...row, title: 'Newer', updatedAt: '2026-11-02T10:00:00Z' },
    ]);

    expect(title()).toHaveValue('Newer');
  });

  it('shows nothing until the response for a key in no cached list', async () => {
    open([]);
    expect(title()).not.toBeInTheDocument();

    release(detail);
    await waitFor(() => expect(title()).toHaveValue('Render curves'));
  });

  it('does not borrow a row from another workspace', () => {
    open([row], 'other');

    expect(title()).not.toBeInTheDocument();
  });

  it('shows the error when the issue turns out to be gone', async () => {
    open();
    expect(title()).toHaveValue('Render curves');

    release(null);
    expect(await screen.findByText(i18n.t('errors.issueNotFound', { key: 'CORE-1' }))).toBeInTheDocument();
    expect(title()).not.toBeInTheDocument();
  });

  it('adds relations without red and says why one failed next to the input', async () => {
    const fetch = client.getConfig().fetch!;
    client.setConfig({
      fetch: async (input: RequestInfo | URL) => {
        const request = input as Request;
        return request.method === 'POST' && new URL(request.url).pathname.endsWith('/relations')
          ? Response.json({ code: 'issue_not_found' }, { status: 404 })
          : fetch(input);
      },
    });
    open();
    release(detail);
    fireEvent.click(screen.getByRole('tab', { name: 'Relations' }));
    const target = await screen.findByRole('combobox', { name: i18n.t('issue.relationTarget') });
    expect(descriptionTab().querySelector('.text-bad')).toBeNull();

    // No search hit: Enter tries the text as a key, and the server says why it can't be related.
    fireEvent.change(target, { target: { value: 'core-99' } });
    fireEvent.keyDown(target, { key: 'Enter' });

    const reason = i18n.t('errors.relation.unknownKey', { key: 'CORE-99' });
    expect(await screen.findByText(reason)).toBeInTheDocument();
    expect(target).toHaveAttribute('aria-invalid', 'true');
    expect(screen.queryByText(i18n.t('errors.relationFailed'))).not.toBeInTheDocument();

    fireEvent.change(target, { target: { value: 'CORE-9' } });
    await waitFor(() => expect(screen.queryByText(reason)).not.toBeInTheDocument());
  });

  it('finds the issue to relate by title and adds the picked hit', async () => {
    const posts: string[] = [];
    const hit: IssueSummary = { ...row, id: '00000000-0000-0000-0000-000000000002', key: 'CORE-7', title: 'Curve renderer on the GPU', state: 'todo' };
    const fetch = client.getConfig().fetch!;
    client.setConfig({
      fetch: async (input: RequestInfo | URL) => {
        const request = input as Request;
        const url = new URL(request.url);
        if (request.method === 'POST' && url.pathname.endsWith('/relations')) {
          posts.push(await request.clone().text());
          return Response.json({}, { status: 201 });
        }
        if (url.pathname.endsWith('/issues') && url.searchParams.get('q') === 'curve') return Response.json({ items: [row, hit], nextCursor: null });
        return fetch(input);
      },
    });
    open();
    release(detail);
    fireEvent.click(screen.getByRole('tab', { name: 'Relations' }));
    const target = await screen.findByRole('combobox', { name: i18n.t('issue.relationTarget') });

    fireEvent.focus(target);
    fireEvent.change(target, { target: { value: 'curve' } });
    // The issue itself is never offered.
    const option = await screen.findByRole('option', { name: /CORE-7/ });
    expect(screen.getAllByRole('option')).toHaveLength(1);
    expect(option).toHaveAttribute('aria-selected', 'true');

    fireEvent.keyDown(target, { key: 'Enter' });
    await waitFor(() => expect(posts).toEqual([JSON.stringify({ type: 'relates', target: 'CORE-7' })]));
    expect(target).toHaveValue('');
  });
});
