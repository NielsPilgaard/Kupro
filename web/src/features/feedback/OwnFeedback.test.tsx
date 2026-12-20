import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, waitFor } from '@testing-library/react';
import { beforeEach, expect, test, vi } from 'vitest';
import { getOwnFeedbackQueryKey } from '../../api/gen/@tanstack/react-query.gen';
import type { FeedbackAppearance } from '../../api/gen';
import { OwnFeedback } from './OwnFeedback';
import { loadWidget, withoutNames, type WidgetOptions } from './widget';

vi.mock('@tanstack/react-router', () => ({
  useRouter: () => router,
}));
vi.mock('../../auth/auth', () => ({ getAccessToken: () => Promise.resolve('token-1') }));
vi.mock('./widget', async (original) => ({ ...(await original<typeof import('./widget')>()), loadWidget: vi.fn() }));

const router = { state: { matches: [{ fullPath: '/' }, { fullPath: '/w/$workspace/issues' }] } };
const destroy = vi.fn();
const createFeedback = vi.fn<(options: WidgetOptions) => { destroy(): void }>(() => ({ destroy }));
const look: FeedbackAppearance = { trigger: 'floating', position: 'bottomRight', buttonText: null, accent: null };

function show(button: FeedbackAppearance | null) {
  const client = new QueryClient();
  client.setQueryData(getOwnFeedbackQueryKey(), { button });
  return render(
    <QueryClientProvider client={client}>
      <OwnFeedback />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  vi.clearAllMocks();
  vi.mocked(loadWidget).mockResolvedValue({ createFeedback });
});

test('relays through the own API with the session, and leaves names out of the route', async () => {
  show({ ...look, position: 'bottomLeft', accent: '#123456' });
  await waitFor(() => expect(createFeedback).toHaveBeenCalledOnce());
  const options = createFeedback.mock.calls[0]![0];
  expect(options).toMatchObject({ endpoint: '/api/v1/me/feedback', position: 'bottom-left', accent: '#123456', locale: 'en' });
  expect(await options.headers()).toEqual({ Authorization: 'Bearer token-1' });
  expect(options.routePattern()).toBe('/w/$workspace/issues');
});

test.each([null, { ...look, trigger: 'none' as const }])('loads nothing where there is no button: %j', (button) => {
  show(button);
  expect(loadWidget).not.toHaveBeenCalled();
});

test('goes when the signed-in pages do', async () => {
  const { unmount } = show(look);
  await waitFor(() => expect(createFeedback).toHaveBeenCalledOnce());
  unmount();
  expect(destroy).toHaveBeenCalledOnce();
});

test('names in request paths become patterns', () => {
  expect(withoutNames('/api/v1/workspaces/acme/projects/WEB/issues?state')).toBe('/api/v1/workspaces/:workspace/projects/:project/issues?state');
  expect(withoutNames('/api/v1/workspaces/acme/labels/secret')).toBe('/api/v1/workspaces/:workspace/labels/:label');
  expect(withoutNames('/api/v1/me')).toBe('/api/v1/me');
});
