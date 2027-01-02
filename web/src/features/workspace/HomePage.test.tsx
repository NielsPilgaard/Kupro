import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, RouterProvider, useParams } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { client } from '../../api/client';
import i18n from '../../i18n';
import { HomePage } from './WorkspacePages';

const At = () => <p>at {(useParams({ strict: false }) as { workspace: string }).workspace}</p>;

describe('The link in an invite email', () => {
  beforeEach(async () => {
    await i18n.changeLanguage('en');
    client.setConfig({
      baseUrl: 'http://test',
      fetch: async (input: RequestInfo | URL) => {
        const path = new URL((input as Request).url).pathname;
        if (path.endsWith('/invites/m1/accept')) return Response.json({ id: 'w2', slug: 'globex', name: 'Globex', role: 'member' });
        if (path.endsWith('/invites')) return Response.json([{ memberId: 'm1', workspaceName: 'Globex', role: 'member' }]);
        // Someone who already has a workspace.
        return Response.json([{ id: 'w1', slug: 'acme', name: 'Acme', role: 'owner' }]);
      },
    });
  });
  afterEach(cleanup);

  function open(path: string) {
    const root = createRootRoute();
    const home = createRoute({ getParentRoute: () => root, path: '/', component: HomePage });
    const workspace = createRoute({ getParentRoute: () => root, path: '/w/$workspace', component: At });
    const router = createRouter({ routeTree: root.addChildren([home, workspace]), history: createMemoryHistory({ initialEntries: [path] }) });
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <RouterProvider router={router as never} />
      </QueryClientProvider>,
    );
  }

  it('shows the invite to someone who already has a workspace, and joins', async () => {
    open('/?invite=m1');
    expect(await screen.findByText("You're invited to Globex.")).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Join' }));
    expect(await screen.findByText('at globex')).toBeTruthy();
  });

  it.each(['/', '/?invite=gone'])('opens the workspace at %s', async (path) => {
    open(path);
    expect(await screen.findByText('at acme')).toBeTruthy();
  });
});
