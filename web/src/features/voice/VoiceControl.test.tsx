import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { client } from '../../api/client';
import { getMeQueryKey } from '../../api/gen/@tanstack/react-query.gen';
import type { MeResponse, VoiceInterpretation } from '../../api/gen/types.gen';
import { applyOperation, interpretAudio } from '../../api/voice';
import { UiProvider } from '../../app/UiContext';
import { ToastProvider } from '../../components/Toasts';
import i18n from '../../i18n';
import { VoiceProvider } from './VoiceControl';

const navigate = vi.hoisted(() => vi.fn());

vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<object>()),
  useNavigate: () => navigate,
  useParams: () => ({}),
  useSearch: () => ({}),
}));
vi.mock('../../lib/microphone', async (original) => ({
  ...(await original<object>()),
  recordUtterance: () => Promise.resolve({ stop: () => Promise.resolve(new Blob(['wav'])), cancel: () => {} }),
}));
vi.mock('../../api/voice', async (original) => ({
  ...(await original<object>()),
  interpretAudio: vi.fn(),
  applyOperation: vi.fn(() => Promise.resolve(() => Promise.resolve())),
}));

const reading: VoiceInterpretation = {
  kind: 'operations',
  text: 'set KUP-12 to done',
  operations: [
    {
      issue: { key: 'KUP-12', title: 'Fix the login', type: 'task', state: 'todo' },
      candidates: [],
      operation: 'state',
      value: 'done',
      valueDisplay: null,
      before: 'todo',
      beforeDisplay: null,
      snippet: null,
      confidence: 1,
      needsIssue: false,
      held: [],
      update: null,
      undo: null,
      create: null,
    },
  ],
  navigate: null,
  reason: null,
  extractor: 'keyword',
  budgetSpent: false,
  suggestion: null,
  examples: [],
};

/** Renders the provider in another workspace, as switching workspaces does. */
let moveTo: (workspace: string) => void = () => {};

/** PATCH /me fails for as many calls as `failures` says, then saves. */
async function show(failures = 0, voiceAutoApply = true) {
  const profile: MeResponse = {
    id: 'u1',
    email: 'mette@fjord.dk',
    displayName: 'Mette',
    locale: 'en',
    timeZone: 'Europe/Copenhagen',
    agent: null,
    voiceButton: 'topBar',
    voiceAutoApply,
    onboarded: true,
  };
  let left = failures;
  client.setConfig({
    baseUrl: 'http://test',
    fetch: async (input: RequestInfo | URL) => {
      const request = input as Request;
      if (new URL(request.url).pathname !== '/api/v1/me') return Response.json({}, { status: 404 });
      if (request.method === 'PATCH') {
        if (left-- > 0) return Response.json({}, { status: 500 });
        Object.assign(profile, JSON.parse(await request.clone().text()));
      }
      return Response.json({ ...profile });
    },
  });
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const app = (workspace: string) => (
    <QueryClientProvider client={qc}>
      <ToastProvider>
        <UiProvider>
          <VoiceProvider workspace={workspace}>
            <p>app</p>
          </VoiceProvider>
        </UiProvider>
      </ToastProvider>
    </QueryClientProvider>
  );
  const { rerender } = render(app('fjord'));
  moveTo = (workspace) => rerender(app(workspace));
  await waitFor(() => expect(qc.getQueryData(getMeQueryKey())).toBeTruthy());
  return qc;
}

/** Hold and let go of Ctrl+Space. */
async function speak() {
  const calls = vi.mocked(interpretAudio).mock.calls.length;
  fireEvent.keyDown(window, { code: 'Space', ctrlKey: true });
  fireEvent.keyUp(window, { code: 'Space' });
  await waitFor(() => expect(interpretAudio).toHaveBeenCalledTimes(calls + 1));
}

const askFirst = () => screen.findByRole('button', { name: 'Ask first' });
const autoApply = (qc: QueryClient) => qc.getQueryData<MeResponse>(getMeQueryKey())?.voiceAutoApply;

describe('Another workspace', () => {
  beforeEach(() => {
    void i18n.changeLanguage('en');
    vi.mocked(interpretAudio).mockReset();
    vi.mocked(applyOperation).mockClear();
  });
  afterEach(cleanup);

  it('a reading that comes back after the switch offers no suggestion: it names the old workspace’s issues', async () => {
    await show();
    let finish!: (r: VoiceInterpretation) => void;
    vi.mocked(interpretAudio).mockReturnValue(new Promise((resolve) => (finish = resolve)));
    await speak();
    moveTo('havn');
    await act(async () => finish({ ...reading, kind: 'none', operations: [], reason: 'notUnderstood', suggestion: 'mark KUP-12 as done', examples: ['open KUP-12'] }));

    expect(await screen.findByRole('dialog')).toHaveTextContent('I didn’t catch a change or a place to go.');
    expect(screen.queryByRole('button', { name: /Did you mean/ })).toBeNull();
    expect(screen.queryByText(/open KUP-12/)).toBeNull();
  });
});

describe('Ask first', () => {
  beforeEach(() => {
    void i18n.changeLanguage('en');
    vi.mocked(interpretAudio).mockReset().mockResolvedValue(reading);
    vi.mocked(applyOperation).mockClear();
  });
  afterEach(cleanup);

  it('holds a command that was already being read when it was pressed', async () => {
    const qc = await show();
    await speak();
    const button = await askFirst();
    expect(applyOperation).toHaveBeenCalledTimes(1);

    let finish!: (r: VoiceInterpretation) => void;
    vi.mocked(interpretAudio).mockReturnValue(new Promise((resolve) => (finish = resolve)));
    await speak();
    fireEvent.click(button);
    await waitFor(() => expect(autoApply(qc)).toBe(false));
    await act(async () => finish(reading));

    expect(await screen.findByRole('button', { name: 'Apply 1 change' })).toBeInTheDocument();
    expect(applyOperation).toHaveBeenCalledTimes(1);
  });

  it('says when the save failed and offers to try again', async () => {
    const qc = await show(1);
    await speak();
    fireEvent.click(await askFirst());

    expect(await screen.findByText(/Couldn’t save that/)).toBeInTheDocument();
    expect(autoApply(qc)).toBe(true);

    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('Kupro asks before it changes anything')).toBeInTheDocument();
    expect(autoApply(qc)).toBe(false);
  });

  it('says when the card’s switch could not be saved, and leaves it there to try again', async () => {
    const qc = await show(1, false);
    await speak();
    const toggle = await screen.findByRole('checkbox', { name: 'From now on, apply sure changes without asking' });
    fireEvent.click(toggle);

    expect(await screen.findByText('Couldn’t save that. Kupro still asks before it changes anything.')).toBeInTheDocument();
    expect(toggle).not.toBeChecked();

    fireEvent.click(toggle);
    await waitFor(() => expect(autoApply(qc)).toBe(true));
    expect(toggle).toBeChecked();
  });
});

describe('pages (task 048 D7)', () => {
  const none: VoiceInterpretation = { kind: 'none', text: 'x', operations: [], navigate: null, reason: null, extractor: 'keyword', budgetSpent: false, suggestion: null, examples: [] };
  beforeEach(() => {
    void i18n.changeLanguage('en');
    navigate.mockClear();
  });
  afterEach(cleanup);

  it('opens the page and says which', async () => {
    vi.mocked(interpretAudio).mockResolvedValue({
      ...none,
      kind: 'navigate',
      navigate: { view: 'newImport', issue: null, project: null, assignee: null, sprint: null, sprintName: null },
      reason: null,
    });
    await show();
    await speak();

    expect((await screen.findAllByText('Opened New import')).length).toBeGreaterThan(0);
    expect(navigate).toHaveBeenCalledExactlyOnceWith({ to: '/w/$workspace/imports/new', params: { workspace: 'fjord' } });
  });

  it.each([
    ['ownersOnly', 'Only workspace Owners can open that page.'],
    ['timeOff', 'Time registration is off in this workspace. An Owner can turn it on in Settings.'],
  ] as const)('stays and says why: %s', async (reason, text) => {
    vi.mocked(interpretAudio).mockResolvedValue({ ...none, reason });
    await show();
    await speak();

    expect((await screen.findAllByText(text)).length).toBeGreaterThan(0);
    expect(navigate).not.toHaveBeenCalled();
  });
});
