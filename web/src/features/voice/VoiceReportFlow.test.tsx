import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { client } from '../../api/client';
import type { CreateVoiceReportRequest, MeResponse, VoiceInterpretation } from '../../api/gen/types.gen';
import { interpretAudio, interpretText } from '../../api/voice';
import { UiProvider } from '../../app/UiContext';
import { ToastProvider } from '../../components/Toasts';
import i18n from '../../i18n';
import { VoiceProvider } from './VoiceControl';

vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<object>()),
  useNavigate: () => vi.fn(),
  useParams: () => ({}),
  useSearch: () => ({}),
  useRouter: () => ({ state: { matches: [{ fullPath: '/w/$workspace/issues' }] } }),
}));
const wav = new Uint8Array([82, 73, 70, 70, 1, 2, 3, 4]);
vi.mock('../../lib/microphone', async (original) => ({
  ...(await original<object>()),
  recordUtterance: () => Promise.resolve({ stop: () => Promise.resolve(new Blob([wav], { type: 'audio/wav' })), cancel: () => {} }),
}));
vi.mock('../../api/voice', async (original) => ({
  ...(await original<object>()),
  interpretAudio: vi.fn(),
  interpretText: vi.fn(),
  applyOperation: vi.fn(() => Promise.resolve(() => Promise.resolve())),
}));

const none: VoiceInterpretation = {
  kind: 'none',
  text: 'but print labels in the next spring',
  operations: [],
  navigate: null,
  reason: 'notUnderstood',
  extractor: 'model',
  budgetSpent: false,
  suggestion: null,
  examples: [],
};
const sure: VoiceInterpretation = {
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

/** Shows the provider in another workspace, as switching workspaces does. */
let switchTo: (workspace: string) => void = () => {};

/** A workspace with reports allowed or off; records what was posted as a report. Another workspace, nord, allows them. */
async function show(voiceReports: 'allowed' | 'off' = 'allowed', voiceAutoApply = false) {
  const sent: CreateVoiceReportRequest[] = [];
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
  client.setConfig({
    baseUrl: 'http://test',
    fetch: async (input: RequestInfo | URL) => {
      const request = input as Request;
      const path = new URL(request.url).pathname;
      if (path === '/api/v1/me') return Response.json(profile);
      if (path === '/api/v1/workspaces/fjord') return Response.json({ slug: 'fjord', name: 'Fjord Labs', role: 'member', voiceReports });
      if (path === '/api/v1/workspaces/nord') return Response.json({ slug: 'nord', name: 'Nord', role: 'member', voiceReports: 'allowed' });
      if (path === '/api/v1/workspaces/fjord/voice/reports' && request.method === 'POST') {
        sent.push((await request.json()) as CreateVoiceReportRequest);
        return Response.json({ id: 'r1' }, { status: 201 });
      }
      if (path === '/api/v1/workspaces/nord/voice/reports') throw new Error('a fjord recording was sent to nord');
      return Response.json({}, { status: 404 });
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
  switchTo = (workspace) => rerender(app(workspace));
  await waitFor(() => expect(qc.getQueryCache().findAll().every((q) => q.state.status !== 'pending')).toBe(true));
  return sent;
}

async function speak() {
  const calls = vi.mocked(interpretAudio).mock.calls.length;
  fireEvent.keyDown(window, { code: 'Space', ctrlKey: true });
  fireEvent.keyUp(window, { code: 'Space' });
  await waitFor(() => expect(interpretAudio).toHaveBeenCalledTimes(calls + 1));
}

const consent = () => screen.getByTestId('voice-report-consent');

describe('voice reports in the voice control (task 059)', () => {
  beforeEach(() => {
    void i18n.changeLanguage('en');
    URL.createObjectURL = vi.fn(() => 'blob:recording');
    URL.revokeObjectURL = vi.fn();
    vi.mocked(interpretAudio).mockReset().mockResolvedValue(none);
    vi.mocked(interpretText).mockReset().mockResolvedValue({ ...none, text: 'labels next sprint pls' });
  });
  afterEach(cleanup);

  it('sends the recording only after Send, with the context and nothing from the workspace', async () => {
    const sent = await show();
    await speak();
    fireEvent.click(await screen.findByRole('button', { name: 'Send this recording to Kupro' }));
    expect(sent).toHaveLength(0);
    fireEvent.change(within(consent()).getByLabelText(/What did you mean/), { target: { value: 'Put Print labels in the next sprint' } });
    fireEvent.click(within(consent()).getByRole('button', { name: 'Send' }));

    expect(await screen.findByText('Sent. Thank you.')).toBeInTheDocument();
    expect(screen.queryByRole('dialog', { name: 'Talk' })).toBeNull();
    expect(sent).toHaveLength(1);
    const report = sent[0]!;
    expect(report).toMatchObject({
      trigger: 'notUnderstood',
      consentTextVersion: 1,
      consentTextLanguage: 'en',
      language: 'en',
      transcript: 'but print labels in the next spring',
      note: 'Put Print labels in the next sprint',
      route: '/w/$workspace/issues',
      button: 'topBar',
      reading: { kind: 'none', reason: 'notUnderstood', view: null, extractor: 'model', operations: null },
    });
    expect(Uint8Array.from(atob(report.audio!), (c) => c.charCodeAt(0))).toEqual(wav);
  });

  it('Don’t send sends nothing, and the offer stays while the card is open', async () => {
    const sent = await show();
    await speak();
    fireEvent.click(await screen.findByRole('button', { name: 'Send this recording to Kupro' }));
    fireEvent.click(within(consent()).getByRole('button', { name: 'Don’t send' }));
    expect(screen.getByRole('button', { name: 'Send this recording to Kupro' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    expect(sent).toHaveLength(0);
  });

  it('a workspace with reports off offers nothing', async () => {
    await show('off');
    await speak();
    expect(await screen.findByLabelText('Or type it')).toBeInTheDocument();
    expect(screen.queryByTestId('voice-report-offer')).toBeNull();
  });

  it('another workspace drops the card and its recording', async () => {
    await show();
    await speak();
    await screen.findByRole('button', { name: 'Send this recording to Kupro' });
    switchTo('nord');
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Talk' })).toBeNull());
    expect(screen.queryByTestId('voice-report-offer')).toBeNull();
  });

  it('a recording still going when the workspace changes is dropped, not read in the new one', async () => {
    await show();
    fireEvent.keyDown(window, { code: 'Space', ctrlKey: true });
    switchTo('nord');
    fireEvent.keyUp(window, { code: 'Space' });
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Talk' })).toBeNull());
    expect(interpretAudio).not.toHaveBeenCalled();
  });

  it('a recording read after a switch is still sent to the workspace it was said in', async () => {
    let read: (reading: VoiceInterpretation) => void = () => {};
    vi.mocked(interpretAudio).mockReturnValue(new Promise((resolve) => (read = resolve)));
    const sent = await show();
    await speak();
    switchTo('nord');
    await waitFor(() => expect(screen.getByText('app')).toBeInTheDocument());
    read(none);
    fireEvent.click(await screen.findByRole('button', { name: 'Send this recording to Kupro' }));
    fireEvent.click(within(consent()).getByRole('button', { name: 'Send' }));
    await screen.findByText('Sent. Thank you.');
    expect(sent).toHaveLength(1);
  });

  it('a typed miss is offered as text, without audio', async () => {
    const sent = await show();
    await speak();
    fireEvent.change(await screen.findByLabelText('Or type it'), { target: { value: 'labels next sprint pls' } });
    fireEvent.submit(screen.getByLabelText('Or type it').closest('form')!);
    fireEvent.click(await screen.findByRole('button', { name: 'Send this text to Kupro' }));
    fireEvent.click(within(consent()).getByRole('button', { name: 'Send' }));
    await screen.findByText('Sent. Thank you.');
    expect(sent[0]).toMatchObject({ trigger: 'notUnderstood', transcript: 'labels next sprint pls', audio: null });
  });

  it('an undone change can be reported from the undone toast', async () => {
    vi.mocked(interpretAudio).mockResolvedValue(sure);
    const sent = await show('allowed', true);
    await speak();
    fireEvent.click(await screen.findByRole('button', { name: 'Undo' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Tell us what went wrong' }));
    expect(screen.getByRole('heading', { name: 'Send this recording to Kupro?' })).toBeInTheDocument();
    fireEvent.click(within(consent()).getByRole('button', { name: 'Send' }));
    await screen.findByText('Sent. Thank you.');
    expect(sent[0]).toMatchObject({ trigger: 'undone', transcript: 'set KUP-12 to done' });
    expect(sent[0]!.audio).toBeTruthy();
  });

  it('a new command drops the last one: its undo no longer offers a report', async () => {
    vi.mocked(interpretAudio).mockResolvedValue(sure);
    await show('allowed', true);
    await speak();
    const undo = await screen.findByRole('button', { name: 'Undo' });
    vi.mocked(interpretAudio).mockResolvedValue(none);
    await speak();
    await screen.findByRole('button', { name: 'Send this recording to Kupro' });
    fireEvent.click(undo);
    expect(await screen.findByText('Undone')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Tell us what went wrong' })).toBeNull();
  });
});
