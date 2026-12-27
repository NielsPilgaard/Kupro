import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { client } from '../../api/client';
import type { ImportResponse, ImportRunResponse } from '../../api/gen/types.gen';
import { UiProvider } from '../../app/UiContext';
import { ToastProvider } from '../../components/Toasts';
import i18n from '../../i18n';
import { ImportPage, ImportsPage } from './ImportsPage';

const run = (state: ImportRunResponse['state'], kind: ImportRunResponse['kind'] = 'commit') =>
  ({ id: 'r1', kind, state, counts: null, error: null, createdAt: '2026-12-25T10:00:00Z', startedAt: null, completedAt: null }) as ImportRunResponse;

const imported = (over: Partial<ImportResponse>) =>
  ({
    id: 'i1', sourceKind: 'csv', baseUrl: null, state: 'active', autoSync: false, hasToken: false, tokenRejectedAt: null, createdAt: '2026-12-25T09:00:00Z',
    lastRunAt: null, lastChangeAt: null, finishedAt: null, lastRun: null, committed: false, recentCommits: [], deletable: true, people: [], ...over,
  }) as ImportResponse;

describe('Cleaning up an import', () => {
  let imp: ImportResponse;
  let runs: ImportRunResponse[];
  let blockers: { kind: string; issueKey: string; id: string }[];

  beforeEach(async () => {
    await i18n.changeLanguage('en');
    blockers = [];
    // jsdom has no layout, so no scrolling either.
    Element.prototype.scrollIntoView = () => {};
    client.setConfig({
      baseUrl: 'http://test',
      fetch: async (input: RequestInfo | URL) => {
        const path = new URL((input as Request).url).pathname;
        if (path.endsWith('/imports/i1/undo')) {
          const check = { editedCount: 0, edited: [], blockerCount: blockers.length, blockers };
          return Response.json((input as Request).method === 'POST' ? { undone: false, check, issues: 0 } : check);
        }
        if (path.endsWith('/imports/i1/runs')) return Response.json(runs);
        if (path.endsWith('/imports/i1')) return Response.json(imp);
        if (path.endsWith('/imports')) return Response.json([imp]);
        return Response.json([]);
      },
    });
  });
  afterEach(cleanup);

  async function open(path: string) {
    const root = createRootRoute();
    const list = createRoute({ getParentRoute: () => root, path: '/w/$workspace/imports', component: ImportsPage });
    const page = createRoute({ getParentRoute: () => root, path: '/w/$workspace/imports/$importId', component: ImportPage });
    const router = createRouter({ routeTree: root.addChildren([list, page]), history: createMemoryHistory({ initialEntries: [path] }) });
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <ToastProvider>
          <UiProvider>
            <RouterProvider router={router as never} />
          </UiProvider>
        </ToastProvider>
      </QueryClientProvider>,
    );
    await screen.findAllByText('CSV file');
    return router;
  }

  it('offers Undo after a run that failed half-way, not Delete', async () => {
    imp = imported({ deletable: false, lastRun: run('failed'), recentCommits: [run('failed')] });
    runs = [run('failed')];
    await open('/w/acme/imports/i1');
    expect(await screen.findByRole('button', { name: 'Undo import' })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Delete import' })).toBeNull();
  });

  it('offers Delete, not Undo, for a setup nobody finished', async () => {
    imp = imported({ lastRun: run('running', 'dryRun') });
    runs = [run('running', 'dryRun')];
    await open('/w/acme/imports/i1');
    expect(await screen.findByRole('button', { name: 'Delete import' })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Undo import' })).toBeNull();
  });

  it('opens the undo check from the list’s link', async () => {
    imp = imported({ deletable: false, lastRun: run('failed'), recentCommits: [run('failed')] });
    runs = [run('failed')];
    const router = await open('/w/acme/imports');
    (await screen.findByRole('link', { name: 'Undo import' })).click();
    expect(await screen.findByRole('alertdialog', { name: 'Undo import' })).toBeTruthy();
    // Only once: a reload doesn't ask again.
    await waitFor(() => expect(router.state.location.search).not.toHaveProperty('undo'));
    expect(screen.getByRole('alertdialog', { name: 'Undo import' })).toBeTruthy();
  });

  it('offers Undo on a finished import, so a team can start over', async () => {
    imp = imported({ state: 'finished', finishedAt: '2026-12-25T11:00:00Z', deletable: false, committed: true });
    runs = [run('succeeded')];
    await open('/w/acme/imports/i1');
    expect(await screen.findByRole('button', { name: 'Undo import' })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Finish migration' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Delete import' })).toBeNull();
  });

  it('checks again when Undo reopens after a refusal', async () => {
    imp = imported({ deletable: false, committed: true });
    runs = [run('succeeded')];
    await open('/w/acme/imports/i1');
    const confirm = async () => within(await screen.findByRole('alertdialog', { name: 'Undo import' })).getByRole<HTMLButtonElement>('button', { name: 'Undo import' });
    (await screen.findByRole('button', { name: 'Undo import' })).click();
    await waitFor(async () => expect((await confirm()).disabled).toBe(false));
    // A comment comes in after the check, so the undo itself is refused.
    blockers = [{ kind: 'comment', issueKey: 'WEB-1', id: 'c1' }];
    (await confirm()).click();
    expect(await screen.findByText(/Undo is blocked/)).toBeTruthy();

    blockers = [];
    screen.getByRole('button', { name: 'Cancel' }).click();
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    screen.getByRole('button', { name: 'Undo import' }).click();
    await waitFor(async () => expect((await confirm()).disabled).toBe(false));
    expect(screen.queryByText(/Undo is blocked/)).toBeNull();
  });
});
